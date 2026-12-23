using System.IO;
using Exception = System.Exception;
#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
#else
using Bricscad.ApplicationServices;
using Bricscad.EditorInput;
using Teigha.Runtime;
#endif

namespace GbtTemplates
{
    public static partial class GbtCommands
    {
        /// <summary>
        /// V15-S3f: extracts the drawing's layers, styles and attributed blocks into a new directory for Pack Studio.
        /// Command line only (runs in accoreconsole); never modifies or saves the drawing.
        /// </summary>
        [CommandMethod("GBTEXPORTPACK")]
        public static void GbtExportPack()
        {
            Document doc = ActiveDocument;
            if (doc == null)
            {
                GbtLog.Warn("GBTEXPORTPACK：没有打开的图纸，未执行抽取。");
                return;
            }
            try
            {
                var opts = new PromptStringOptions("\n输出院标抽取目录: ") { AllowSpaces = true };
                PromptResult input = doc.Editor.GetString(opts);
                // Paths copied from Explorer come wrapped in quotes.
                string outputDir = input.Status == PromptStatus.OK ? (input.StringResult ?? "").Trim().Trim('"').Trim() : "";
                if (outputDir.Length == 0)
                {
                    Message(doc, "已取消院标抽取，未写入任何文件。");
                    return;
                }

                GbtDwgPackSnapshot snapshot;
                string error;
                // File name only: the full path may expose user or project folders in the exported file.
                if (!GbtDwgPackReader.TryExtract(doc.Database, Path.GetFileName(doc.Name), out snapshot, out error) ||
                    !GbtDwgPackSnapshot.TryWrite(outputDir, snapshot, out error))
                {
                    GbtLog.Warn("GBTEXPORTPACK：" + error);
                    Message(doc, "院标抽取失败：" + error);
                    return;
                }

                Message(doc, "已抽取图层 " + snapshot.Layers.Count + "（支持 " + snapshot.SupportedLayerCount + "）、文字样式 " +
                    snapshot.TextStyles.Count + "、标注样式 " + snapshot.DimStyles.Count + "、含属性图块 " + snapshot.Blocks.Count +
                    " -> " + Path.GetFullPath(outputDir));
                if (snapshot.Diagnostics.Count > 0)
                    Message(doc, "共 " + snapshot.Diagnostics.Count + " 条诊断，详见 " + GbtDwgPackSnapshot.ReportFileName + "。");
            }
            catch (Exception ex)
            {
                GbtLog.Error(ex);
                Message(doc, "院标抽取失败：" + ex.Message);
            }
        }
    }
}
