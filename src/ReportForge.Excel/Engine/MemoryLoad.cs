namespace AspNet.Core.ReportForge.Excel;

/// <summary>How much of the memory the process may use is taken, from 0 to 1. A seam so that tests do not need a full machine.</summary>
internal interface IMemoryLoad
{
    double Fraction { get; }
}

internal sealed class GcMemoryLoad : IMemoryLoad
{
    public double Fraction
    {
        get
        {
            var info = GC.GetGCMemoryInfo();
            return info.TotalAvailableMemoryBytes > 0 ? (double)info.MemoryLoadBytes / info.TotalAvailableMemoryBytes : 0;
        }
    }
}
