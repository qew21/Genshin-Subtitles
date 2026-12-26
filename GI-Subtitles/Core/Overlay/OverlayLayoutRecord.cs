using System.Collections.Generic;

namespace GI_Subtitles.Core.Overlay
{
    public sealed class OverlayLayoutRecord
    {
        public List<RegionPairRecord> RegionPairs { get; set; }

        public int VoicePrimaryId { get; set; }

        public int NextPairId { get; set; }

        public OverlayRect DarkScreenDisplay { get; set; }

        public OverlayRect DialogueOptionDisplay { get; set; }

        public bool RecognizeDarkScreenSubtitles { get; set; } = true;

        public bool RecognizeDialogueOptions { get; set; }

        // Before per-game opt-in, a layout could inherit the global Genshin
        // setting even though the switch was hidden for that game.
        public bool DialogueOptionScanConfigured { get; set; }

        public bool LegacyRegion2ReviewPending { get; set; }

        public int LegacyRegion2ReviewPairId { get; set; }

        public LegacyRegionSlots Legacy { get; set; }
    }
}
