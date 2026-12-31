using LogGrokX.Platform;

namespace LogGrokX
{
    public class ViewSettings
    {
        public string Language { get; set; } = "system";

        public enum ViewBigLine
        {
            Prune = 0,
            Break
        }

        public ViewBigLine BigLine { get; set; } = ViewBigLine.Break;
        public int BigLineSize { get; set; } = 9728;
        public int CollapseToLines { get; set; } = 20;

        public AccentColorKind AccentColor { get; set; } = AccentColorKind.Blue;

        public bool TimelineAtTop { get; set; }

        public bool TimelineVisible { get; set; } = true;

        public double LogFontSize { get; set; } = 12;

        public bool RememberColumnWidths { get; set; }

        public bool GroupByThread { get; set; }

        public bool ShowThreadGroupSeparators { get; set; } = true;

        public bool UseMessageFoldingGutter { get; set; } = true;

        public bool DetectBinary { get; set; } = true;

        public bool DetectPem { get; set; } = true;

        public bool DetectBase64 { get; set; } = true;

        public bool DetectHex { get; set; } = true;

        public enum UpdateModeKind
        {
            Disabled = 0,
            Check,
            Install
        }

        public UpdateModeKind UpdateMode { get; set; } = UpdateModeKind.Check;

        public bool ShowUpdateIndicator { get; set; } = true;
    }
}
