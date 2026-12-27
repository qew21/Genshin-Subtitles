using System.Collections.Generic;
using System.Windows.Controls;
using GI_Subtitles.Core.Config;
using GI_Subtitles.Core.Overlay;
using GI_Subtitles.Common;

namespace GI_Subtitles.Views
{
    public partial class MainWindow
    {
        private readonly Dictionary<string, string> _subtitleOverflow = new Dictionary<string, string>();

        private void FitLiveSubtitle(TextBlock block, string slot, bool visible, int? ordinal = null)
        {
            if (!visible) { _subtitleOverflow.Remove(slot); return; }
            SubtitleTextLayoutResult result = SubtitleTextLayout.Apply(block, block.Width, block.Height, Config.Get("Size", 20));
            if (result.Fits) { _subtitleOverflow.Remove(slot); return; }
            string signature = block.Width + ":" + block.Height + ":" + block.FontSize + ":" + block.Text;
            if (_subtitleOverflow.TryGetValue(slot, out string previous) && previous == signature) return;
            _subtitleOverflow[slot] = signature;
            Logger.Log.Warn($"Subtitle overflow: slot={slot}, size={block.Width}x{block.Height}, font={block.FontSize}. Enlarge the display region.");
            _overlaySession.NoteSubtitleOverflow(ordinal);
        }

        internal System.Windows.Rect SubtitleCanvasRect(OverlayRect display) => OverlayGeometry.ToCanvas(OverlayCanvas, display);
    }
}
