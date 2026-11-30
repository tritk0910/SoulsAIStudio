using SoulsAiStudio.Core.Backup;
using SoulsAiStudio.Core.Formats.Luabnd;
using SoulsAiStudio.Core.IO;
using SoulsAiStudio.Core.Lua.Analysis;
using SoulsAiStudio.Core.Lua.Decompile;

namespace SoulsAiStudio.Core.Project;

/// <summary>An AI script opened for editing.</summary>
public sealed class ScriptDocument
{
    internal ScriptDocument(ProjectScript script, string text, bool wasBytecode, LuabndSource source)
    {
        Script = script;
        SavedText = text;
        WasBytecode = wasBytecode;
        LoadedFrom = source;
    }

    public ProjectScript Script { get; }
    /// <summary>Text as last loaded/saved. The editor owns the live buffer.</summary>
    public string SavedText { get; private set; }
    /// <summary>The script was compiled bytecode and was decompiled for editing; saving writes plain text.</summary>
    public bool WasBytecode { get; }
    public LuabndSource LoadedFrom { get; private set; }

    /// <summary>Records a successful save (call on the UI thread).</summary>
    public void MarkSaved(string text)
    {
        SavedText = text;
        if (LoadedFrom == LuabndSource.Game) LoadedFrom = LuabndSource.ModPacked; // first save created the mod copy
    }
}

/// <param name="Warning">Non-null when the save was partial (game file written, unpacked copy not).</param>
public sealed record SaveResult(IReadOnlyList<string> WrittenFiles, string? Warning);

/// <summary>
/// The open project: resolves files, opens scripts (decompiling bytecode on first open) and saves them back
/// into the mod folder with backups. Never writes into the game folder.
/// </summary>
public sealed class ProjectSession
{
    private readonly LuaDecompiler _decompiler;

    public ProjectSession(SasProject project, string decompilerExe)
    {
        Project = project;
        Catalog = new ScriptCatalog(project.GameDir, project.ModDir);
        Backups = new BackupService(project.BackupDir, project.IsReadOnly ? project.ProjectDir : project.ModDir);
        _decompiler = new LuaDecompiler(LuaDecompiler.ResolveExePath(project.DecompilerPath, decompilerExe), project.CacheDir);
    }

    public SasProject Project { get; }
    public ScriptCatalog Catalog { get; }
    public BackupService Backups { get; }

    /// <summary>Told about every file this session writes into the mod (so a file watcher ignores our own saves).</summary>
    public IOwnWriteTracker? WriteTracker { get; set; }

    public async Task<ScriptDocument> OpenAsync(ProjectScript script, CancellationToken ct = default)
    {
        ScriptCatalog catalog = CatalogFor(script);
        LuabndSource source = catalog.Locate(script.Luabnd)
            ?? throw new FileNotFoundException(script.IsExternal
                ? $"Luabnd '{script.Luabnd}' not found in mod '{script.SourceModName}' or the game."
                : $"Luabnd '{script.Luabnd}' not found in mod or game.");
        LuabndArchive archive = await Task.Run(() => catalog.Open(script.Luabnd), ct);
        LuabndEntry entry = archive.Find(script.EntryPath)
            ?? throw new FileNotFoundException($"'{script.EntryPath}' is not in {script.Luabnd}.");

        if (!entry.IsBytecode)
            return new ScriptDocument(script, entry.GetText(), wasBytecode: false, source);

        string text = await _decompiler.DecompileAsync(entry.Bytes, entry.FileName, ct);
        return new ScriptDocument(script, text, wasBytecode: true, source);
    }

    private readonly Dictionary<string, ScriptCatalog> _otherMods = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The catalog a script is read from: the project's, or that of the other mod it comes from.</summary>
    public ScriptCatalog CatalogFor(ProjectScript script) => script.IsExternal ? CatalogForMod(script.SourceMod!) : Catalog;

    /// <summary>Catalog of another mod folder (read only), with this project's game folder.</summary>
    public ScriptCatalog CatalogForMod(string modDir)
    {
        string mod = Path.GetFullPath(modDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        lock (_otherMods)
        {
            if (!_otherMods.TryGetValue(mod, out var c)) _otherMods[mod] = c = new ScriptCatalog(Project.GameDir, mod);
            return c;
        }
    }

    private readonly Dictionary<string, SemaphoreSlim> _luabndLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _locksGate = new();

    private SemaphoreSlim LockFor(string luabnd)
    {
        lock (_locksGate)
        {
            if (!_luabndLocks.TryGetValue(luabnd, out var s)) _luabndLocks[luabnd] = s = new SemaphoreSlim(1, 1);
            return s;
        }
    }

    /// <summary>
    /// Saves <paramref name="text"/> into the mod folder: repacked <c>.luabnd.dcx</c> first (what the game loads),
    /// then the unpacked <c>.lua</c> if the mod has a WitchyBND folder. If the luabnd only exists in the game, a mod
    /// copy is created. Every overwritten file is backed up beforehand. Saves of the same luabnd are serialized, so
    /// two scripts of one map (e.g. <c>_battle</c> + <c>_logic</c>) never overwrite each other's edits.
    /// <para>Does not mutate <paramref name="doc"/>; call <see cref="ScriptDocument.MarkSaved"/> on the UI thread.</para>
    /// </summary>
    public async Task<SaveResult> SaveAsync(ScriptDocument doc, string text, CancellationToken ct = default)
    {
        if (doc.Script.IsExternal)
            throw new InvalidOperationException($"{doc.Script.FileName} is read from another mod ({doc.Script.SourceModName}) to view only; it can't be saved.");
        string luabnd = doc.Script.Luabnd;
        SemaphoreSlim gate = LockFor(luabnd);
        await gate.WaitAsync(ct);
        try
        {
            return await Task.Run(() => SaveLocked(doc.Script, text), ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private SaveResult SaveLocked(ProjectScript script, string text)
    {
        string luabnd = script.Luabnd;
        string unpackedDir = Catalog.ModUnpackedDir(luabnd);
        string packedPath = Catalog.ModPackedPath(luabnd);

        bool hasUnpacked = WitchyBnd4Manifest.FindIn(unpackedDir) != null; // Witchy or Yabber folder
        LuabndArchive archive = hasUnpacked ? Catalog.OpenModUnpackedMerged(luabnd)
            : File.Exists(packedPath) ? LuabndArchive.LoadPacked(packedPath)
            : LuabndArchive.LoadPacked(Catalog.GamePackedPath(luabnd)); // first save: copy from game
        LuabndEntry entry = archive.Find(script.EntryPath)
            ?? throw new FileNotFoundException($"'{script.EntryPath}' is not in {luabnd}.");
        string unpackedFile = Path.Combine(unpackedDir, entry.DiskPath.Replace('\\', Path.DirectorySeparatorChar));

        var targets = hasUnpacked ? new List<string> { packedPath, unpackedFile } : new List<string> { packedPath };
        EnsureWritable(targets);
        Backups.BackupBeforeSave(targets);

        entry.SetText(text);
        byte[] packed = archive.ToPackedBytes(); // build before touching disk
        using var own = WriteTracker.Track(hasUnpacked ? [packedPath, unpackedDir] : [packedPath]);
        var written = new List<string>();
        AtomicFile.WriteAllBytes(packedPath, packed);
        written.Add(packedPath);
        try
        {
            if (hasUnpacked) written.AddRange(archive.SaveUnpackedChanges(unpackedDir));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SaveResult(written, $"The game file was saved, but the unpacked copy could not be updated: {ex.Message}");
        }
        if (HotReloadStub.Has(text))
        {
            try { written.AddRange(WriteHotReloadFiles(script, text)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new SaveResult(written, $"Saved, but the hot reload copy could not be written: {ex.Message}");
            }
        }
        else
        {
            try { DeleteHotReloadFiles(script); } // block taken out: no stale copy left in the mod
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return new SaveResult(written, null);
    }

    // ---------- in-game hot reload (HotReloadStub) ----------

    /// <summary>Folder (in the mod) of the plain .lua copies the in-game hot reload stub loads with <c>loadfile</c>.</summary>
    public string HotReloadDir => Path.Combine(Project.ModDir, "script", "sas_hotreload");

    /// <summary>Absolute paths of the script copy and of its version file, e.g. <c>...\sas_hotreload\m11_02_00_00\540300_battle.lua</c>.</summary>
    public (string Script, string Version) HotReloadPaths(ProjectScript script)
    {
        string dir = Path.GetFullPath(Path.Combine(HotReloadDir, script.Luabnd));
        string file = Path.Combine(dir, script.FileName);
        return (file, Path.ChangeExtension(file, ".version"));
    }

    /// <summary>Writes the script copy, then a new version (the stub reloads when the version changes).</summary>
    private List<string> WriteHotReloadFiles(ProjectScript script, string text)
    {
        var (file, version) = HotReloadPaths(script);
        using var own = WriteTracker.Track(file, version);
        AtomicFile.WriteAllText(file, text);
        AtomicFile.WriteAllText(version, HotReloadStub.VersionFileText(DateTime.Now.ToString("yyyyMMdd-HHmmss.fff")));
        return [file, version];
    }

    /// <summary>Removes the hot reload copy of a script (after its stub was taken out and saved). Missing files are fine.</summary>
    public void DeleteHotReloadFiles(ProjectScript script)
    {
        var (file, version) = HotReloadPaths(script);
        using var own = WriteTracker.Track(file, version);
        foreach (var f in new[] { version, file })
            if (File.Exists(f)) File.Delete(f);
        try
        {
            string dir = Path.GetDirectoryName(file)!;
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            if (Directory.Exists(HotReloadDir) && !Directory.EnumerateFileSystemEntries(HotReloadDir).Any()) Directory.Delete(HotReloadDir);
        }
        catch (IOException) { }
    }

    // ---------- unpack / repack (WitchyBND / Yabber folders) ----------

    /// <summary>
    /// Repacks the mod's unpacked folder (<c>script\&lt;name&gt;-luabnd-dcx\</c>, Witchy or Yabber manifest) into
    /// <c>script\&lt;name&gt;.luabnd.dcx</c> in the mod, exactly as WitchyBND/Yabber would: the folder's content wins.
    /// The old .dcx is backed up first. Returns the written path.
    /// </summary>
    public async Task<string> RepackAsync(string luabnd, CancellationToken ct = default)
    {
        SemaphoreSlim gate = LockFor(luabnd);
        await gate.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                string dir = Catalog.ModUnpackedDir(luabnd);
                if (WitchyBnd4Manifest.FindIn(dir) == null)
                    throw new FileNotFoundException($"{luabnd} has no unpacked folder (with a Witchy or Yabber xml) in the mod.");
                string packedPath = Catalog.ModPackedPath(luabnd);
                LuabndArchive archive = LuabndArchive.LoadUnpacked(dir);
                byte[] bytes = archive.ToPackedBytes(); // build before touching disk
                EnsureWritable([packedPath]);
                // Fail before taking a backup, not halfway through the write.
                if (File.Exists(packedPath) && File.GetAttributes(packedPath).HasFlag(FileAttributes.ReadOnly))
                    throw new ReadOnlyFileException(Path.GetFullPath(packedPath));
                Backups.BackupBeforeSave([packedPath]);
                using var own = WriteTracker.Track(packedPath);
                AtomicFile.WriteAllBytes(packedPath, bytes);
                // The .dcx now holds exactly the folder's content: give it the folder's newest time so the folder reads
                // "in sync" (not ".dcx is newer"), and an older unpacked file never looks newer than this repack.
                if (Catalog.Status(luabnd).UnpackedNewest is { } newest) File.SetLastWriteTimeUtc(packedPath, newest);
                return packedPath;
            }, ct);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Unpacks <c>&lt;name&gt;.luabnd.dcx</c> (the mod's copy, else the game's) into the mod's
    /// <c>script\&lt;name&gt;-luabnd-dcx\</c> in WitchyBND format. Refuses if that folder already has files.
    /// Returns the folder.
    /// </summary>
    public async Task<string> UnpackAsync(string luabnd, CancellationToken ct = default)
    {
        SemaphoreSlim gate = LockFor(luabnd);
        await gate.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                string dir = Catalog.ModUnpackedDir(luabnd);
                if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
                    throw new IOException($"{Path.GetFileName(dir)} already exists in the mod and is not empty; nothing was overwritten.");
                string modPacked = Catalog.ModPackedPath(luabnd);
                string source = File.Exists(modPacked) ? modPacked : Catalog.GamePackedPath(luabnd);
                if (!File.Exists(source)) throw new FileNotFoundException($"{luabnd}.luabnd.dcx not found in the mod or the game.");
                LuabndArchive archive = LuabndArchive.LoadPacked(source);
                EnsureWritable(archive.UnpackPaths(dir)); // every file, not just the manifest
                using var own = WriteTracker.Track(dir);
                var files = archive.UnpackTo(dir, luabnd + ".luabnd.dcx");
                if (source == modPacked)
                {
                    // Same content as the mod's .dcx: give the files its time so the folder doesn't look "changed → repack".
                    DateTime t = File.GetLastWriteTimeUtc(modPacked);
                    foreach (string f in files) File.SetLastWriteTimeUtc(f, t);
                }
                return dir;
            }, ct);
        }
        finally { gate.Release(); }
    }

    private void EnsureWritable(IEnumerable<string> paths)
    {
        if (Project.IsReadOnly)
            throw new InvalidOperationException("This project has no mod folder (read-only): nothing can be saved. Create a project with a mod folder to edit.");
        string mod = Path.GetFullPath(Project.ModDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (string p in paths)
        {
            if (!Path.GetFullPath(p).StartsWith(mod, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Refusing to write outside the mod folder: {p}");
            if (WritePolicy.WhyBlocked(p, [Project.GameDir], Project.ModDir) is { } why)
                throw new InvalidOperationException(why);
        }
    }
}
