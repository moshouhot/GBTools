using System;
using System.Collections.Generic;
using Exception = System.Exception;

#if AUTOCAD
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
#else
using Teigha.DatabaseServices;
using Teigha.Geometry;
#endif

namespace GbtTemplates
{
    /// <summary>WCS XY bounds of a model selection (GeometricExtents union; Z is projected away).</summary>
    internal sealed class GbtSelectionBounds
    {
        public double MinX;
        public double MinY;
        public double MaxX;
        public double MaxY;
        public double Width { get { return MaxX - MinX; } }
        public double Height { get { return MaxY - MinY; } }
        public double CenterX { get { return (MinX + MaxX) / 2.0; } }
        public double CenterY { get { return (MinY + MaxY) / 2.0; } }
        /// <summary>Entities whose finite extents were merged.</summary>
        public int EntityCount;
        /// <summary>Xline / Ray entities skipped as infinite construction lines.</summary>
        public int ExcludedInfiniteCount;
        /// <summary>True when any merged extent has Z thickness or a non-zero Z plane (XY projection used).</summary>
        public bool Has3dExtent;
    }

    /// <summary>
    /// Read-only conversion of selected CAD entities to pure-logic WCS bounds. Entities are opened ForRead only;
    /// nothing is upgraded, transformed, erased, exploded or rebuilt.
    /// </summary>
    internal static class GbtSelectionExtents
    {
        private const double ZEps = 1e-6;
        private const double SizeEps = 1e-9;

        internal static bool TryGetSelectionBounds(Transaction tr, Database db, ObjectId expectedSpaceId, ObjectId[] ids,
            out GbtSelectionBounds bounds, out string error)
        {
            bounds = null;
            error = null;
            if (tr == null || db == null)
            {
                error = "内部错误：事务或数据库为空。";
                return false;
            }
            if (ids == null || ids.Length == 0)
            {
                error = "未选择任何图元。";
                return false;
            }

            var seen = new HashSet<ObjectId>();
            var result = new GbtSelectionBounds
            {
                MinX = double.MaxValue,
                MinY = double.MaxValue,
                MaxX = double.MinValue,
                MaxY = double.MinValue,
            };
            int invalid = 0;
            int viewports = 0;
            string firstReason = null;

            foreach (ObjectId id in ids)
            {
                if (!seen.Add(id)) continue;

                if (id.IsNull || id.IsErased || id.IsEffectivelyErased || id.Database != db)
                {
                    invalid++;
                    if (firstReason == null) firstReason = "对象已删除或不属于当前图纸";
                    continue;
                }

                DBObject obj = tr.GetObject(id, OpenMode.ForRead, false);
                Entity ent = obj as Entity;
                if (ent == null)
                {
                    invalid++;
                    if (firstReason == null) firstReason = "对象不是图元";
                    continue;
                }
                if (ent is Viewport)
                {
                    viewports++;
                    continue;
                }
                if (ent.OwnerId != expectedSpaceId)
                {
                    invalid++;
                    if (firstReason == null) firstReason = "图元不在当前空间";
                    continue;
                }

                // Host probe: Xline/Ray GeometricExtents throws eInvalidExtents; detect them before reading extents.
                if (ent is Xline || ent is Ray)
                {
                    result.ExcludedInfiniteCount++;
                    continue;
                }

                Extents3d ext;
                if (!TryReadExtents(ent, out ext))
                {
                    invalid++;
                    if (firstReason == null) firstReason = "无法读取有效范围（" + ent.GetType().Name + "）";
                    continue;
                }

                Point3d mn = ext.MinPoint;
                Point3d mx = ext.MaxPoint;
                if (mn.X < result.MinX) result.MinX = mn.X;
                if (mn.Y < result.MinY) result.MinY = mn.Y;
                if (mx.X > result.MaxX) result.MaxX = mx.X;
                if (mx.Y > result.MaxY) result.MaxY = mx.Y;
                if (Math.Abs(mx.Z - mn.Z) > ZEps || Math.Abs(mn.Z) > ZEps) result.Has3dExtent = true;
                result.EntityCount++;
            }

            if (viewports > 0)
            {
                error = "选择中包含 " + viewports + " 个视口对象；模型空间框选套框不支持视口，请重新选择。";
                return false;
            }
            if (invalid > 0)
            {
                error = "选择中有 " + invalid + " 个图元无法确定有效范围（" + firstReason +
                    "）。为避免图形未被完整套入，已停止，请排除这些对象后重新选择。";
                return false;
            }
            if (result.EntityCount == 0)
            {
                error = result.ExcludedInfiniteCount > 0
                    ? "选择中仅有构造线/射线（" + result.ExcludedInfiniteCount + " 个），没有可计算范围的有限图元。"
                    : "选择中没有可计算范围的图元。";
                return false;
            }
            if (!(result.Width > SizeEps || result.Height > SizeEps))
            {
                error = "所选图元的总范围宽高均为零（例如仅有点），无法推荐图幅。";
                return false;
            }

            bounds = result;
            return true;
        }

        /// <summary>Narrow per-entity guard: only the extents read itself is caught.</summary>
        private static bool TryReadExtents(Entity ent, out Extents3d ext)
        {
            ext = new Extents3d();
            Extents3d e;
            try
            {
                e = ent.GeometricExtents;
            }
            catch (Exception)
            {
                return false;
            }
            Point3d mn = e.MinPoint;
            Point3d mx = e.MaxPoint;
            if (!GbtValidation.IsFinite(mn.X) || !GbtValidation.IsFinite(mn.Y) || !GbtValidation.IsFinite(mn.Z) ||
                !GbtValidation.IsFinite(mx.X) || !GbtValidation.IsFinite(mx.Y) || !GbtValidation.IsFinite(mx.Z))
                return false;
            if (!(mn.X <= mx.X && mn.Y <= mx.Y)) return false;
            ext = e;
            return true;
        }
    }
}
