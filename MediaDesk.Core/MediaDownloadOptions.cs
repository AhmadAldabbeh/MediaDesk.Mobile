namespace MediaDesk.Core;

public enum DownloadFormat { Original, Mp4, WebM, Mp3, M4a, Wav }

public sealed record MediaDownloadOptions(DownloadFormat Format, int? MaxHeight = null);
