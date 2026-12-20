#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using DSAnimStudio;
using SoulsAiStudio.Core.Formats.Params;

namespace SoulsAiStudio.App
{
    /// <summary>ThrowParam rows from DSAS's loaded gameparam (raw row bytes at <see cref="SekiroParamOffsets"/>), for the Throws window. Sekiro only.</summary>
    public sealed partial class DsasBridge
    {
        private (object Param, List<ThrowRow> Rows)? _throwRows;

        /// <summary>Character number of the loaded anibnd (c5400.anibnd.dcx → 5400), null when none.</summary>
        public int? LoadedChrNumber => LoadedAnibnd is { } p ? ThrowRow.ChrNumber(Path.GetFileName(p)) : null;

        /// <summary>The document (DSAS tab) in front, as an opaque key; each tab has its own scene.</summary>
        public object? CurrentDocumentKey => zzz_DocumentManager.CurrentDocument;

        /// <summary>Every ThrowParam row; null + reason when the params are not there (not Sekiro, not loaded, another layout).</summary>
        public List<ThrowRow>? ThrowRows(out string? error)
        {
            error = null;
            try
            {
                var doc = zzz_DocumentManager.CurrentDocument;
                if (doc?.ParamManager == null) { error = "Load a character first."; return null; }
                if (doc.GameRoot.GameType != SoulsAssetPipeline.SoulsGames.SDT) { error = "ThrowParam is read for Sekiro only."; return null; }
                var param = doc.ParamManager.GetParam("ThrowParam");
                if (param == null) { error = "ThrowParam is not in the gameparam."; return null; }
                if (_throwRows is { } c && ReferenceEquals(c.Param, param)) return c.Rows;
                if (param.DetectedSize >= 0 && param.DetectedSize < SekiroParamOffsets.ThrowRowSize) { error = $"ThrowParam rows are {param.DetectedSize} bytes, not Sekiro's {SekiroParamOffsets.ThrowRowSize}."; return null; }
                var rows = new List<ThrowRow>();
                foreach (var r in param.Rows)
                {
                    var br = param.GetRowReader(r);
                    long start = br.Position;
                    if (start + SekiroParamOffsets.ThrowRowSize > br.Length) continue;
                    rows.Add(ThrowRow.Read(r.ID, br.GetBytes(start, SekiroParamOffsets.ThrowRowSize)));
                }
                _throwRows = (param, rows);
                return rows;
            }
            catch (Exception ex) { error = ex.GetBaseException().Message; return null; }
        }
    }
}
