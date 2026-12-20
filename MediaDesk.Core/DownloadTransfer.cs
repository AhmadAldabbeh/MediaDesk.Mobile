namespace MediaDesk.Core;

public readonly record struct DownloadTransfer(long Bytes, long? TotalBytes, bool CanResume, bool IsMerging = false);
