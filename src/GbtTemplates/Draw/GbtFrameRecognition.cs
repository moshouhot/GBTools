using System;
using System.Globalization;

#if AUTOCAD
using Autodesk.AutoCAD.DatabaseServices;
#else
using Teigha.DatabaseServices;
#endif

namespace GbtTemplates
{
    /// <summary>Identity stored on a frame's anchor Line as GBTOOLS FRAME XData (schema v1).</summary>
    internal sealed class GbtFrameIdentity
    {
        /// <summary>Canonical display paper name ("A0+1/4", "A3×4"), never CadKey.</summary>
        public string Paper;
        public bool Landscape;
        /// <summary>Target plot scale denominator N.</summary>
        public double Scale;
        public ObjectId TitleBlockId;
        public bool IsPaperSpace;
        public ObjectId ViewportId;
        public bool HasOuterBorder;
        public bool HasTitleBlock;
        public bool HasViewport;
    }

    /// <summary>
    /// Frozen GBTOOLS XData schema v1 (host-verified on AutoCAD 2024/2026, see .agent/api-contract-V14-S3.md §2).
    /// Legacy frames without XData are reported as unrecognized and never patched.
    /// </summary>
    internal static class GbtFrameRecognition
    {
        internal const string RegAppName = "GBTOOLS";
        internal const string RecordTypeFrame = "FRAME";
        internal const short SchemaVersion = 1;
        internal const short FlagOuterBorder = 1;
        internal const short FlagTitleBlock = 2;
        internal const short FlagViewport = 4;
        internal const short KnownFlagsMask = FlagOuterBorder | FlagTitleBlock | FlagViewport;
        internal const string TitleBlockPrefix = "GBT_TB_";
        private const int EntryCount = 10;

        private static readonly int[] ExpectedCodes =
        {
            (int)DxfCode.ExtendedDataRegAppName,   // 1001
            (int)DxfCode.ExtendedDataAsciiString,  // 1000 FRAME
            (int)DxfCode.ExtendedDataInteger16,    // 1070 version
            (int)DxfCode.ExtendedDataAsciiString,  // 1000 paper
            (int)DxfCode.ExtendedDataInteger16,    // 1070 landscape
            (int)DxfCode.ExtendedDataReal,         // 1040 scale
            (int)DxfCode.ExtendedDataHandle,       // 1005 title block
            (int)DxfCode.ExtendedDataInteger16,    // 1070 space
            (int)DxfCode.ExtendedDataHandle,       // 1005 viewport
            (int)DxfCode.ExtendedDataInteger16,    // 1070 flags
        };

        /// <summary>Reuses an existing GBTOOLS RegApp; the table is upgraded only when the entry is missing.</summary>
        internal static void EnsureRegistered(Transaction tr, Database db)
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (rat.Has(RegAppName)) return;
            rat.UpgradeOpen();
            var rec = new RegAppTableRecord { Name = RegAppName };
            rat.Add(rec);
            tr.AddNewlyCreatedDBObject(rec, true);
        }

        internal static short ComputeFlags(GbtFrameIdentity identity)
        {
            short flags = 0;
            if (identity.HasOuterBorder) flags |= FlagOuterBorder;
            if (identity.HasTitleBlock) flags |= FlagTitleBlock;
            if (identity.HasViewport) flags |= FlagViewport;
            return flags;
        }

        /// <summary>Writes the v1 record onto an anchor that is already database-resident (valid handle).</summary>
        internal static void Write(Transaction tr, Database db, Entity anchor, GbtFrameIdentity identity)
        {
            if (tr == null) throw new ArgumentNullException("tr");
            if (db == null) throw new ArgumentNullException("db");
            if (anchor == null) throw new ArgumentNullException("anchor");
            if (identity == null) throw new ArgumentNullException("identity");

            PaperSpec spec;
            if (!GbtCatalog.TryGetFramePaper(identity.Paper, out spec))
                throw new InvalidOperationException("未知图幅，无法写入图框标识：" + identity.Paper);
            if (!GbtValidation.IsFinite(identity.Scale) || identity.Scale < GbtValidation.ScaleMin || identity.Scale > GbtValidation.ScaleMax)
                throw new InvalidOperationException("比例无效，无法写入图框标识。");
            if (identity.HasTitleBlock == identity.TitleBlockId.IsNull)
                throw new InvalidOperationException("图框标识的标题栏标记与标题栏对象不一致。");
            if (identity.HasViewport == identity.ViewportId.IsNull)
                throw new InvalidOperationException("图框标识的视口标记与视口对象不一致。");

            EnsureRegistered(tr, db);

            string tbHandle = !identity.TitleBlockId.IsNull
                ? tr.GetObject(identity.TitleBlockId, OpenMode.ForRead).Handle.ToString()
                : "0";
            string vpHandle = !identity.ViewportId.IsNull
                ? tr.GetObject(identity.ViewportId, OpenMode.ForRead).Handle.ToString()
                : "0";
            short flags = ComputeFlags(identity);

            if (!anchor.IsWriteEnabled) anchor.UpgradeOpen();
            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, RegAppName),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, RecordTypeFrame),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, SchemaVersion),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, spec.Name),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, identity.Landscape ? (short)1 : (short)0),
                new TypedValue((int)DxfCode.ExtendedDataReal, identity.Scale),
                new TypedValue((int)DxfCode.ExtendedDataHandle, tbHandle),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, identity.IsPaperSpace ? (short)1 : (short)0),
                new TypedValue((int)DxfCode.ExtendedDataHandle, vpHandle),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, flags)))
            {
                anchor.XData = rb;
            }
        }

        /// <summary>Strict v1 reader. Any mismatch returns false with a reason; nothing is repaired.</summary>
        internal static bool TryRead(Transaction tr, Database db, ObjectId anchorId, out GbtFrameIdentity identity, out string reason)
        {
            identity = null;
            reason = null;
            if (tr == null || db == null)
            {
                reason = "内部错误：事务或数据库为空。";
                return false;
            }
            if (anchorId.IsNull || anchorId.IsErased || anchorId.IsEffectivelyErased || anchorId.Database != db)
            {
                reason = "图框锚实体无效或已删除。";
                return false;
            }
            Entity anchor = tr.GetObject(anchorId, OpenMode.ForRead, false) as Entity;
            if (anchor == null)
            {
                reason = "图框锚对象不是图元。";
                return false;
            }

            TypedValue[] values;
            using (ResultBuffer rb = anchor.GetXDataForApplication(RegAppName))
            {
                if (rb == null)
                {
                    reason = "未包含 GBTOOLS 图框标识。";
                    return false;
                }
                values = rb.AsArray();
            }

            if (values == null || values.Length != EntryCount)
            {
                reason = "GBTOOLS 标识字段数量不正确（" + (values == null ? 0 : values.Length) + "，应为 " + EntryCount + "）。";
                return false;
            }
            for (int i = 0; i < EntryCount; i++)
            {
                if (values[i].TypeCode != ExpectedCodes[i])
                {
                    reason = "GBTOOLS 标识第 " + i + " 项类型码为 " + values[i].TypeCode + "，应为 " + ExpectedCodes[i] + "。";
                    return false;
                }
            }

            string app = values[0].Value as string;
            if (!string.Equals(app, RegAppName, StringComparison.Ordinal))
            {
                reason = "注册应用名称不是 GBTOOLS。";
                return false;
            }
            string recordType = values[1].Value as string;
            if (!string.Equals(recordType, RecordTypeFrame, StringComparison.Ordinal))
            {
                reason = "GBTOOLS 记录类型不是 FRAME。";
                return false;
            }
            short version;
            if (!TryGetShort(values[2], out version) || version != SchemaVersion)
            {
                reason = "不支持的 GBTOOLS 图框标识版本。";
                return false;
            }
            PaperSpec spec;
            if (!GbtCatalog.TryGetFramePaper(values[3].Value as string, out spec))
            {
                reason = "图框标识中的图幅无法识别：" + (values[3].Value as string);
                return false;
            }
            short landscape;
            if (!TryGetShort(values[4], out landscape) || (landscape != 0 && landscape != 1))
            {
                reason = "图框标识中的方向值无效。";
                return false;
            }
            if (!(values[5].Value is double))
            {
                reason = "图框标识中的比例类型无效。";
                return false;
            }
            double scale = (double)values[5].Value;
            if (!GbtValidation.IsFinite(scale) || scale < GbtValidation.ScaleMin || scale > GbtValidation.ScaleMax)
            {
                reason = "图框标识中的比例超出范围。";
                return false;
            }
            short space;
            if (!TryGetShort(values[7], out space) || (space != 0 && space != 1))
            {
                reason = "图框标识中的空间值无效。";
                return false;
            }
            short flags;
            if (!TryGetShort(values[9], out flags) || flags < 0 || (flags & ~KnownFlagsMask) != 0)
            {
                reason = "图框标识中包含未知标志位。";
                return false;
            }

            bool isPaperSpace = space == 1;
            bool hasOuter = (flags & FlagOuterBorder) != 0;
            if (!TryCheckAnchorSpace(tr, db, anchor, isPaperSpace, out reason))
                return false;
            FrameEnvelope env;
            if (!TryBuildEnvelope(anchor, spec, landscape == 1, scale, isPaperSpace, hasOuter, out env, out reason))
                return false;

            ObjectId tbId;
            Box tbBox;
            if (!TryResolveTitleBlock(tr, db, anchor, env, spec, values[6], (flags & FlagTitleBlock) != 0,
                    out tbId, out tbBox, out reason))
                return false;
            ObjectId vpId;
            if (!TryResolveViewport(tr, db, anchor, env, isPaperSpace, scale, tbBox, values[8], (flags & FlagViewport) != 0,
                    out vpId, out reason))
                return false;

            identity = new GbtFrameIdentity
            {
                Paper = spec.Name,
                Landscape = landscape == 1,
                Scale = scale,
                TitleBlockId = tbId,
                IsPaperSpace = space == 1,
                ViewportId = vpId,
                HasOuterBorder = (flags & FlagOuterBorder) != 0,
                HasTitleBlock = (flags & FlagTitleBlock) != 0,
                HasViewport = (flags & FlagViewport) != 0,
            };
            return true;
        }

        private static bool TryGetShort(TypedValue tv, out short value)
        {
            value = 0;
            if (tv.Value is short)
            {
                value = (short)tv.Value;
                return true;
            }
            return false;
        }

        private static bool TryParseHandle(TypedValue tv, out long value)
        {
            value = 0;
            string hex = tv.Value as string;
            if (string.IsNullOrEmpty(hex)) return false;
            return long.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value) && value >= 0;
        }

        /// <summary>Resolves a non-zero handle without creating stub ids; null/erased results fail.</summary>
        private static bool TryOpenHandle(Transaction tr, Database db, long value, out ObjectId id, out DBObject obj)
        {
            obj = null;
            if (!db.TryGetObjectId(new Handle(value), out id)) return false;
            if (id.IsNull || id.IsErased || id.IsEffectivelyErased) return false;
            obj = tr.GetObject(id, OpenMode.ForRead, false);
            return obj != null;
        }

        /// <summary>Axis-aligned rectangle in drawing units.</summary>
        private sealed class Box
        {
            public double X1, Y1, X2, Y2;

            public Box(double x1, double y1, double x2, double y2)
            {
                X1 = Math.Min(x1, x2); Y1 = Math.Min(y1, y2);
                X2 = Math.Max(x1, x2); Y2 = Math.Max(y1, y2);
            }
        }

        /// <summary>
        /// V14-S3-R1-01: the drawing-unit envelope implied by the anchor Line and the XData
        /// (paper, landscape, scale, space, outer-border flag). Referenced objects must lie inside it.
        /// </summary>
        private sealed class FrameEnvelope
        {
            public double G;        // geometry scale: 1 in paper space, N in model space
            public double Tol;      // Max(0.01, 0.01*G)
            public double MinX, MaxX, MinY, MaxY;
            public bool HasOuter;

            public bool Contains(Box b)
            {
                return b.X1 >= MinX - Tol && b.X2 <= MaxX + Tol && b.Y1 >= MinY - Tol && b.Y2 <= MaxY + Tol;
            }
        }

        private static bool IsFiniteValue(double v) { return GbtValidation.IsFinite(v); }

        /// <summary>The anchor must live in model space for a model frame and in a paper layout block for a paper frame.</summary>
        private static bool TryCheckAnchorSpace(Transaction tr, Database db, Entity anchor, bool isPaperSpace, out string reason)
        {
            reason = null;
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            ObjectId modelId = bt[BlockTableRecord.ModelSpace];
            if (!isPaperSpace)
            {
                if (anchor.OwnerId != modelId)
                {
                    reason = "图框标识声明为模型空间，但图框锚不在模型空间中。";
                    return false;
                }
                return true;
            }
            BlockTableRecord owner = anchor.OwnerId.IsNull ? null
                : tr.GetObject(anchor.OwnerId, OpenMode.ForRead, false) as BlockTableRecord;
            if (owner == null || anchor.OwnerId == modelId || !owner.IsLayout)
            {
                reason = "图框标识声明为图纸空间，但图框锚不在图纸空间布局中。";
                return false;
            }
            return true;
        }

        private static bool TryBuildEnvelope(Entity anchor, PaperSpec spec, bool landscape, double scale, bool isPaperSpace,
            bool hasOuter, out FrameEnvelope env, out string reason)
        {
            env = null;
            reason = null;
            Line line = anchor as Line;
            if (line == null)
            {
                reason = "图框锚不是直线。";
                return false;
            }
            double g = isPaperSpace ? 1.0 : scale;
            double paperW = landscape ? spec.Width : spec.Height;
            double paperH = landscape ? spec.Height : spec.Width;
            double tol = Math.Max(0.01, 0.01 * g);
            double sx = line.StartPoint.X, sy = line.StartPoint.Y, ex = line.EndPoint.X, ey = line.EndPoint.Y;
            if (!IsFiniteValue(sx) || !IsFiniteValue(sy) || !IsFiniteValue(ex) || !IsFiniteValue(ey))
            {
                reason = "图框锚坐标无效。";
                return false;
            }
            if (Math.Abs(sy - ey) > tol)
            {
                reason = "图框锚不是水平直线。";
                return false;
            }
            double minX = Math.Min(sx, ex), maxX = Math.Max(sx, ex);
            double length = maxX - minX;
            if (length <= tol)
            {
                reason = "图框锚长度无效。";
                return false;
            }
            if (hasOuter ? Math.Abs(length - paperW * g) > tol : length > paperW * g + tol)
            {
                reason = "图框锚长度与图框标识中的图幅、方向和比例不一致。";
                return false;
            }
            env = new FrameEnvelope
            {
                G = g,
                Tol = tol,
                MinX = minX,
                MaxX = maxX,
                MinY = sy,
                MaxY = sy + paperH * g,
                HasOuter = hasOuter,
            };
            return true;
        }

        private static bool TryResolveTitleBlock(Transaction tr, Database db, Entity anchor, FrameEnvelope env, PaperSpec spec,
            TypedValue tv, bool flagged, out ObjectId id, out Box tbBox, out string reason)
        {
            id = ObjectId.Null;
            tbBox = null;
            reason = null;
            long val;
            if (!TryParseHandle(tv, out val))
            {
                reason = "图框标识中的标题栏句柄格式无效。";
                return false;
            }
            if (!flagged)
            {
                if (val != 0)
                {
                    reason = "图框标识未标记标题栏，但包含标题栏句柄。";
                    return false;
                }
                return true;
            }
            if (val <= 0)
            {
                reason = "图框标识标记了标题栏，但标题栏句柄为空。";
                return false;
            }
            ObjectId tbId;
            DBObject obj;
            if (!TryOpenHandle(tr, db, val, out tbId, out obj))
            {
                reason = "图框标识引用的标题栏不存在或已删除。";
                return false;
            }
            BlockReference br = obj as BlockReference;
            if (br == null || br.OwnerId != anchor.OwnerId || br.Name == null ||
                !br.Name.StartsWith(TitleBlockPrefix, StringComparison.OrdinalIgnoreCase))
            {
                reason = "图框标识引用的对象不是同一空间中的 GBTools 标题栏。";
                return false;
            }

            // Paper binding: "_<CadKey>_T" so A3 never accepts A3_X4; discipline/height/layout/_v3[_n] are free.
            string paperKey = string.IsNullOrEmpty(spec.CadKey) ? spec.Name : spec.CadKey;
            if (br.Name.IndexOf("_" + paperKey + "_T", StringComparison.OrdinalIgnoreCase) < 0)
            {
                reason = "图框标识引用的标题栏不属于该图幅（" + br.Name + "）。";
                return false;
            }

            double g = env.G, tol = env.Tol;
            if (Math.Abs(br.ScaleFactors.X - g) > tol || Math.Abs(br.ScaleFactors.Y - g) > tol)
            {
                reason = "图框标识引用的标题栏比例与图框比例不一致。";
                return false;
            }

            if (!HasTitleBlockAttributes(tr, br))
            {
                reason = "图框标识引用的标题栏属性结构不正确。";
                return false;
            }

            double tbW = GbtCatalog.TitleBlockWidth * g;
            double tbH = GbtCatalog.TitleBlockHeight * g;
            double bx = br.Position.X, by = br.Position.Y;
            if (!IsFiniteValue(bx) || !IsFiniteValue(by))
            {
                reason = "图框标识引用的标题栏位置无效。";
                return false;
            }
            var box = new Box(bx, by, bx + tbW, by + tbH);
            if (!env.HasOuter)
            {
                // Anchor is the inner bottom edge; the title block sits on its right end.
                if (Math.Abs(bx - (env.MaxX - tbW)) > tol || Math.Abs(by - env.MinY) > tol)
                {
                    reason = "图框标识引用的标题栏不在该图框内框右下角。";
                    return false;
                }
            }
            else
            {
                double right = (env.MaxX - (bx + tbW)) / g;
                double bottom = (by - env.MinY) / g;
                if (!env.Contains(box) ||
                    right < -0.01 || right > GbtValidation.MarginMax + 0.01 ||
                    bottom < -0.01 || bottom > GbtValidation.MarginMax + 0.01)
                {
                    reason = "图框标识引用的标题栏不在该图框范围内。";
                    return false;
                }
            }
            id = tbId;
            tbBox = box;
            return true;
        }

        /// <summary>Exactly F01..F10 (GB4) or F01..F12 (GEN) attribute references.</summary>
        private static bool HasTitleBlockAttributes(Transaction tr, BlockReference br)
        {
            AttributeCollection atts = br.AttributeCollection;
            int count = atts.Count;
            if (count != 10 && count != 12) return false;
            var seen = new bool[count];
            foreach (ObjectId attId in atts)
            {
                if (attId.IsNull || attId.IsErased) return false;
                AttributeReference ar = tr.GetObject(attId, OpenMode.ForRead, false) as AttributeReference;
                if (ar == null || ar.Tag == null) return false;
                string tag = ar.Tag.Trim();
                int n;
                if (tag.Length != 3 || (tag[0] != 'F' && tag[0] != 'f') ||
                    !int.TryParse(tag.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out n) ||
                    n < 1 || n > count || seen[n - 1])
                    return false;
                seen[n - 1] = true;
            }
            return true;
        }

        private static bool TryResolveViewport(Transaction tr, Database db, Entity anchor, FrameEnvelope env, bool isPaperSpace,
            double scale, Box tbBox, TypedValue tv, bool flagged, out ObjectId id, out string reason)
        {
            id = ObjectId.Null;
            reason = null;
            long val;
            if (!TryParseHandle(tv, out val))
            {
                reason = "图框标识中的视口句柄格式无效。";
                return false;
            }
            if (!flagged)
            {
                if (val != 0)
                {
                    reason = "图框标识未标记视口，但包含视口句柄。";
                    return false;
                }
                return true;
            }
            if (!isPaperSpace)
            {
                reason = "模型空间图框标识不能引用图纸空间视口。";
                return false;
            }
            if (val <= 0)
            {
                reason = "图框标识标记了视口，但视口句柄为空。";
                return false;
            }
            ObjectId vpId;
            DBObject obj;
            if (!TryOpenHandle(tr, db, val, out vpId, out obj))
            {
                reason = "图框标识引用的视口不存在或已删除。";
                return false;
            }
            Viewport vp = obj as Viewport;
            if (vp == null || vp.OwnerId != anchor.OwnerId || vp.Number == 1)
            {
                reason = "图框标识引用的对象不是同一布局中的浮动视口。";
                return false;
            }

            double expected = 1.0 / scale;
            double cs = vp.CustomScale;
            if (!IsFiniteValue(cs) || Math.Abs(cs - expected) > Math.Max(1e-6, expected * 1e-4))
            {
                reason = "图框标识引用的视口比例与图框比例不一致。";
                return false;
            }

            double w = vp.Width, h = vp.Height;
            double cx = vp.CenterPoint.X, cy = vp.CenterPoint.Y;
            if (!IsFiniteValue(w) || !IsFiniteValue(h) || !(w > 0) || !(h > 0) || !IsFiniteValue(cx) || !IsFiniteValue(cy))
            {
                reason = "图框标识引用的视口尺寸无效。";
                return false;
            }
            var vpBox = new Box(cx - w / 2.0, cy - h / 2.0, cx + w / 2.0, cy + h / 2.0);
            if (!env.Contains(vpBox))
            {
                reason = "图框标识引用的视口不在该图框范围内。";
                return false;
            }
            if (tbBox != null)
            {
                double ox = Math.Min(vpBox.X2, tbBox.X2) - Math.Max(vpBox.X1, tbBox.X1);
                double oy = Math.Min(vpBox.Y2, tbBox.Y2) - Math.Max(vpBox.Y1, tbBox.Y1);
                if (ox > 0.01 && oy > 0.01)
                {
                    reason = "图框标识引用的视口与该图框标题栏重叠。";
                    return false;
                }
            }
            id = vpId;
            return true;
        }
    }
}
