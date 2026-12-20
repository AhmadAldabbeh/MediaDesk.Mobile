namespace MediaDesk.Core;

public sealed class MediaPageNotSupportedException(Uri? page = null) :
    InvalidOperationException("This page did not expose a downloadable media file.")
{
    internal Uri? Page { get; } = page;
}
