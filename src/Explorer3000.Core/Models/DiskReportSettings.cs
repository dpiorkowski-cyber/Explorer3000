using Explorer3000.Services;

namespace Explorer3000.Models;

/// <summary>Ostatnio wybrane opcje raportu z analizy zajętości dla LLM (okno „Raport do czatu AI”).</summary>
public sealed class DiskReportSettings
{
    public int MaxChars { get; set; } = DiskReportOptions.DefaultMaxChars;
    public int TreeDepth { get; set; } = DiskReportOptions.DefaultTreeDepth;
    public bool Anonymize { get; set; }

    public void Normalize()
    {
        if (!DiskReportOptions.CharLimits.Contains(MaxChars)) MaxChars = DiskReportOptions.DefaultMaxChars;
        if (!DiskReportOptions.TreeDepths.Contains(TreeDepth)) TreeDepth = DiskReportOptions.DefaultTreeDepth;
    }
}
