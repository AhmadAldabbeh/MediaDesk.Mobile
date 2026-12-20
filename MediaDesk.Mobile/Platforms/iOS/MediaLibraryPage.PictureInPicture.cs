using AVKit;
using UIKit;

namespace MediaDesk.Mobile;

internal sealed partial class MediaLibraryPage
{
    private void ConfigureIosPictureInPicture()
    {
        if (_player.Handler?.PlatformView is UIView view && FindPlayerController(view) is { } controller)
        {
            controller.AllowsPictureInPicturePlayback = true;
            controller.CanStartPictureInPictureAutomaticallyFromInline = _continueInBackground;
        }
    }

    private static AVPlayerViewController? FindPlayerController(UIView view)
    {
        if (view.NextResponder is AVPlayerViewController controller) return controller;
        foreach (var child in view.Subviews)
            if (FindPlayerController(child) is { } result) return result;
        return null;
    }
}
