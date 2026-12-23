namespace GBToolsPackStudio
{
    /// <summary>Single entry point shared by the GUI and the CLI; all pack logic lives in <see cref="PackCompiler"/>.</summary>
    internal static class StudioService
    {
        public static StudioResult NewProject(NewProjectRequest request) => PackCompiler.NewProject(request);

        public static StudioResult Validate(string path) => PackCompiler.Validate(path);

        public static StudioResult BuildPack(PackBuildRequest request) => PackCompiler.Build(request);

        /// <summary>Three-sheet workbook (layers / styles / disciplines) from the project's raw JSON; data.xlsxPath + data.sheets row counts.</summary>
        public static StudioResult ExportXlsx(string projectRoot, string outputXlsxPath) => PackWorkbook.Export(projectRoot, outputXlsxPath);

        /// <summary>Workbook + base project → NEW project directory (the base is never modified); data.sheets has the imported row counts.</summary>
        public static StudioResult ImportXlsx(string xlsxPath, string projectRoot, string outputProjectDir) => PackWorkbook.Import(xlsxPath, projectRoot, outputProjectDir);

        /// <summary>Read-only review of a GBTEXPORTPACK snapshot: data.layers, skippedLayers, textStyleCandidates, dimStyleCandidates, blockCandidates.</summary>
        public static StudioResult InspectDwg(string snapshotRoot) => DwgSnapshotImporter.Inspect(snapshotRoot);

        /// <summary>Snapshot + base project → NEW project directory (neither input is modified); several usable styles need an explicit choice.</summary>
        public static StudioResult ImportDwg(DwgImportRequest request) => DwgSnapshotImporter.Import(request);
    }
}
