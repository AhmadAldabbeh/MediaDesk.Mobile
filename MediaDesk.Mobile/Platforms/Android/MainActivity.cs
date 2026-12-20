using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace MediaDesk.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, SupportsPictureInPicture = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter(new[] { Intent.ActionView }, Categories = new[] { Intent.CategoryDefault }, DataMimeType = "video/*")]
[IntentFilter(new[] { Intent.ActionView }, Categories = new[] { Intent.CategoryDefault }, DataMimeType = "audio/*")]
public class MainActivity : MauiAppCompatActivity
{
    internal event Action<bool>? FloatingVideoChanged;
    internal event Action? LeavingForHome;
    internal event Action<global::Android.Views.MotionEvent>? ScreenTouch;

    public override bool DispatchTouchEvent(global::Android.Views.MotionEvent? motion)
    {
        if (motion is not null) ScreenTouch?.Invoke(motion);
        return base.DispatchTouchEvent(motion);
    }

    protected override void OnUserLeaveHint()
    {
        base.OnUserLeaveHint();
        LeavingForHome?.Invoke();
    }

    public override void OnPictureInPictureModeChanged(bool isInPictureInPictureMode,
        global::Android.Content.Res.Configuration? newConfig)
    {
        base.OnPictureInPictureModeChanged(isInPictureInPictureMode, newConfig);
        FloatingVideoChanged?.Invoke(isInPictureInPictureMode);
    }

    private const int MediaRequest = 7301;
    private TaskCompletionSource<bool>? _mediaChange;
    private TaskCompletionSource<string?>? _folderRequest;

    internal async Task<string?> PickDocumentAsync(bool folder)
    {
        if (_folderRequest is not null) return null;
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _folderRequest = pending;
        try
        {
            using var intent = new Intent(folder ? Intent.ActionOpenDocumentTree : Intent.ActionOpenDocument);
            if (!folder)
            {
                intent.AddCategory(Intent.CategoryOpenable);
                intent.SetType("*/*");
            }
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission | ActivityFlags.GrantPersistableUriPermission);
            StartActivityForResult(intent, 7302);
            return await pending.Task;
        }
        finally { _folderRequest = null; }
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;
        if (intent?.Action == Intent.ActionView && intent.Data is { } uri)
            ExternalMediaRequested?.Invoke(uri.ToString()!);
    }

    internal event Action<string>? ExternalMediaRequested;

    internal async Task<bool> RequestMediaChangeAsync(PendingIntent request)
    {
        if (_mediaChange is not null)
            throw new InvalidOperationException("An Android media request is already open.");
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _mediaChange = pending;
        try
        {
            StartIntentSenderForResult(request.IntentSender, MediaRequest, null, 0, 0, 0);
            return await pending.Task;
        }
        finally { _mediaChange = null; }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Android.Content.Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == MediaRequest)
            _mediaChange?.TrySetResult(resultCode == Result.Ok);
        if (requestCode == 7302 && _folderRequest is { } pending)
        {
            try
            {
                if (resultCode != Result.Ok || data?.Data is not { } tree)
                {
                    pending.TrySetResult(null);
                    return;
                }
                var grants = data.Flags & (ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
                ContentResolver!.TakePersistableUriPermission(tree, grants);
                pending.TrySetResult(tree.ToString());
            }
            catch (Exception error) { pending.TrySetException(error); }
        }
    }
}



