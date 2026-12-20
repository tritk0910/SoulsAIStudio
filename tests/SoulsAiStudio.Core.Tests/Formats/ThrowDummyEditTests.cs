using System.Buffers.Binary;
using System.Numerics;
using SoulsAiStudio.Core.Formats.Chr;
using SoulsAiStudio.Core.Formats.Params;
using SoulsAiStudio.Core.Tests.TestSupport;
using SoulsFormats;

namespace SoulsAiStudio.Core.Tests.Formats;

/// <summary>
/// Throws window "Held at" editing: a dummy poly moved / added in a chrbnd, and a ThrowParam row pointed at it, patched
/// in place in the parambnd. Real game files are only read; every write goes to memory.
/// </summary>
public class ThrowDummyEditTests
{
    private static string Game(params string[] p) => Path.Combine([TestPaths.SekiroInstallDir, .. p]);

    /// <summary>A minimal PARAM file: header, row table (12- or 24-byte entries), row data.</summary>
    private static byte[] FakeParam(bool longOffsets, params (int Id, byte[] Data)[] rows)
    {
        int table = longOffsets ? 0x40 : 0x30, entry = longOffsets ? 0x18 : 0x0C;
        int data = table + rows.Length * entry;
        var b = new byte[data + rows.Sum(r => r.Data.Length) + 4];
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x0A), (ushort)rows.Length);
        b[0x2D] = (byte)(longOffsets ? 0x05 : 0x00);
        for (int i = 0; i < rows.Length; i++)
        {
            var e = b.AsSpan(table + i * entry);
            BinaryPrimitives.WriteInt32LittleEndian(e, rows[i].Id);
            if (longOffsets) BinaryPrimitives.WriteInt64LittleEndian(e[8..], data);
            else BinaryPrimitives.WriteUInt32LittleEndian(e[4..], (uint)data);
            rows[i].Data.CopyTo(b, data);
            data += rows[i].Data.Length;
        }
        return b;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RowDataOffset_FindsEachRow(bool longOffsets)
    {
        var p = FakeParam(longOffsets, (10, new byte[8]), (20, [1, 2, 3, 4, 5, 6, 7, 8]), (30, new byte[8]));
        Assert.Equal([10, 20, 30], ParamPatch.Rows(p).Select(r => r.Id));
        long o = ParamPatch.RowDataOffset(p, 20)!.Value;
        Assert.Equal(1, p[o]);
        Assert.Null(ParamPatch.RowDataOffset(p, 25));
    }

    [Fact]
    public void FreeId_SkipsUsedOnes()
    {
        Assert.Equal((short)523, ChrbndDummies.FreeId([520, 521, 522, 600], 520));
        Assert.Equal((short)900, ChrbndDummies.FreeId([520], 900));
    }

    [RequiresSekiroInstallFact]
    public void Chrbnd_NewDummy_IsWrittenAndEverythingElseKept()
    {
        OodleSupport.EnsureLoaded();
        byte[] original = File.ReadAllBytes(Game("chr", "c0000.chrbnd.dcx"));
        var chr = ChrbndDummies.Read(original);
        var src = chr.Flver.Dummies.First(d => d.ReferenceID > 0);
        short id = chr.FreeId(src.ReferenceID + 1)!.Value;
        int count = chr.Flver.Dummies.Count;
        var placement = new DummyPlacement(src.Position + new Vector3(0.1f, 0.2f, -0.3f), Vector3.UnitZ, Vector3.UnitY, true);

        chr.Apply([new DummyChange(id, src.ReferenceID, placement)]);
        byte[] written = chr.Write();

        var back = ChrbndDummies.Read(written);
        Assert.Equal(count + 1, back.Flver.Dummies.Count);
        var d = back.First(id)!;
        Assert.Equal(placement, DummyPlacement.Of(d));
        Assert.Equal(src.ParentBoneIndex, d.ParentBoneIndex);
        Assert.Equal(src.AttachBoneIndex, d.AttachBoneIndex);
        Assert.Equal(DummyPlacement.Of(src), DummyPlacement.Of(back.First(src.ReferenceID)!));
        Assert.Equal(chr.CompressionName, back.CompressionName);

        var a = BND4.Read(original);
        var b = BND4.Read(written);
        Assert.Equal(a.Files.Select(f => (f.ID, f.Name)), b.Files.Select(f => (f.ID, f.Name)));
        foreach (var (fa, fb) in a.Files.Zip(b.Files))
            if (!fa.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase))
                Assert.Equal(fa.Bytes, fb.Bytes);
        Assert.Throws<InvalidOperationException>(() => back.Apply([new DummyChange(id, src.ReferenceID, placement)]));
    }

    [RequiresSekiroInstallTheory]
    [InlineData("c0000")]
    [InlineData("c7110")]
    [InlineData("c5400")]
    public void Chrbnd_Written_KeepsTheModel(string name)
    {
        // SoulsFormats lays the FLVER out again (c5400 gets 0x40 bytes less padding, face counts in the header are
        // recomputed), so compare what the game reads: bones, materials, dummies, every vertex and index.
        OodleSupport.EnsureLoaded();
        var chr = ChrbndDummies.Read(File.ReadAllBytes(Game("chr", name + ".chrbnd.dcx")));
        var a = chr.Flver;
        var b = ChrbndDummies.Read(chr.Write()).Flver;
        Assert.Equal(a.Nodes.Select(n => (n.Name, n.ParentIndex, n.Translation, n.Rotation, n.Scale)), b.Nodes.Select(n => (n.Name, n.ParentIndex, n.Translation, n.Rotation, n.Scale)));
        Assert.Equal(a.Materials.Select(m => (m.Name, m.MTD, m.Textures.Count)), b.Materials.Select(m => (m.Name, m.MTD, m.Textures.Count)));
        Assert.Equal(a.Dummies.Select(DummyPlacement.Of), b.Dummies.Select(DummyPlacement.Of));
        Assert.Equal(a.Meshes.Count, b.Meshes.Count);
        for (int m = 0; m < a.Meshes.Count; m++)
        {
            var ma = a.Meshes[m];
            var mb = b.Meshes[m];
            Assert.Equal(ma.Vertices.Select(v => (v.Position, v.Normal, v.BoneWeights, v.BoneIndices)), mb.Vertices.Select(v => (v.Position, v.Normal, v.BoneWeights, v.BoneIndices)));
            Assert.Equal(ma.Vertices.SelectMany(v => v.UVs), mb.Vertices.SelectMany(v => v.UVs));
            Assert.Equal(ma.FaceSets.SelectMany(f => f.Indices), mb.FaceSets.SelectMany(f => f.Indices));
            Assert.Equal(ma.BoneIndices, mb.BoneIndices);
        }
    }

    [RequiresSekiroInstallFact]
    public void Chrbnd_MoveDummy_ChangesOnlyThatOne()
    {
        OodleSupport.EnsureLoaded();
        var chr = ChrbndDummies.Read(File.ReadAllBytes(Game("chr", "c0000.chrbnd.dcx")));
        var before = chr.Flver.Dummies.Select(DummyPlacement.Of).ToList();
        var target = chr.Flver.Dummies.First(d => d.ReferenceID > 0);
        int index = chr.Flver.Dummies.IndexOf(target);
        var moved = DummyPlacement.Of(target) with { Position = target.Position + Vector3.UnitX };

        chr.Apply([new DummyChange(target.ReferenceID, null, moved)]);
        var back = ChrbndDummies.Read(chr.Write());

        for (int i = 0; i < before.Count; i++)
            Assert.Equal(i == index ? moved : before[i], DummyPlacement.Of(back.Flver.Dummies[i]));
    }

    [RequiresSekiroInstallFact]
    public void Parambnd_ThrowSorbDummy_PatchesOnlyThoseTwoBytes()
    {
        OodleSupport.EnsureLoaded();
        byte[] original = File.ReadAllBytes(Game("param", "gameparam", "gameparam.parambnd.dcx"));
        var bnd = BND4.Read(original);
        var throwEntry = bnd.Files.First(f => f.Name.EndsWith("ThrowParam.param", StringComparison.OrdinalIgnoreCase));
        int rowId = ParamPatch.Rows(throwEntry.Bytes)
            .First(r => r.Id > 0 && ThrowRow.Read(r.Id, throwEntry.Bytes.AsSpan((int)r.DataOffset, SekiroParamOffsets.ThrowRowSize)).AtkSorbDmyId > 0).Id;
        var row = ParamPatch.ReadThrowRow(original, rowId)!;

        byte[] written = ParamPatch.WithThrowSorbDummy(original, rowId, thrower: true, 777);

        Assert.Equal(row with { AtkSorbDmyId = 777 }, ParamPatch.ReadThrowRow(written, rowId));
        var after = BND4.Read(written);
        Assert.Equal(bnd.Compression?.Type, after.Compression?.Type);
        foreach (var (fa, fb) in bnd.Files.Zip(after.Files))
        {
            Assert.Equal(fa.Name, fb.Name);
            if (!ReferenceEquals(fa, throwEntry)) { Assert.Equal(fa.Bytes, fb.Bytes); continue; }
            int diff = fa.Bytes.Zip(fb.Bytes).Count(p => p.First != p.Second);
            Assert.InRange(diff, 1, 2);
            Assert.Equal(fa.Bytes.Length, fb.Bytes.Length);
        }
        Assert.Throws<InvalidDataException>(() => ParamPatch.WithThrowSorbDummy(original, -12345, true, 1));
    }
}
