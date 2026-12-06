using System;
using System.Collections.Generic;

namespace GI_Subtitles.Common
{
    /// <summary>
    /// Ordered resources for one selected language. Main, overlay and medium groups
    /// are downloaded separately so each layer can be validated and merged predictably.
    /// </summary>
    public sealed class TextMapDownloadPlan
    {
        public IReadOnlyList<Uri> MainFiles { get; internal set; }
        public IReadOnlyList<Uri> OverlayFiles { get; internal set; }
        public IReadOnlyList<Uri> MediumFiles { get; internal set; }
    }
}
