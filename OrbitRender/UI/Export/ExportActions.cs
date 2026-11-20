namespace OrbitRender.UI.Export
{
    /// <summary>Command names exchanged between the export window and its session.</summary>
    internal static class ExportActions
    {
        internal const string Field = "field";
        internal const string Tab = "tab";
        internal const string InsertVariable = "insert-variable";
        internal const string PresetSave = "preset-save";
        internal const string PresetDelete = "preset-delete";
        internal const string SaveDefault = "save-default";
        internal const string BrowseOutput = "browse-output";
        internal const string OutputSave = "output-save";
        internal const string AudioPreview = "audio-preview";
        internal const string RefreshEncoders = "refresh-encoders";
        internal const string RenderFull = "render-full";
        internal const string RenderSelection = "render-selection";
        internal const string QueueAddFull = "queue-add-full";
        internal const string QueueAddSelection = "queue-add-selection";
        internal const string QueueStart = "queue-start";
        internal const string QueuePause = "queue-pause";
        internal const string QueueClear = "queue-clear";
        internal const string RecoverAudio = "recover-audio";
        internal const string QueueUp = "queue-up";
        internal const string QueueDown = "queue-down";
        internal const string QueueRemove = "queue-remove";
        internal const string QueueOpen = "queue-open";
    }
}
