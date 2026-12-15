namespace RvtMcp.Plugin.Reports.Model
{
    /// <summary>Why a .bwreport file was not exported or imported (BW-REPORT-001 RC-SHR-05, RC-SEC).</summary>
    public enum ReportShareError { None, TooLarge, InvalidFormat, WrongProduct, NewerVersion, Invalid, ReadFailed, WriteFailed }
}
