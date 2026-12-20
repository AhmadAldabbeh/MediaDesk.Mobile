using CommunityToolkit.Maui;
namespace MediaDesk.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp() => MauiApp.CreateBuilder()
        .UseMauiApp<App>()
        .UseMauiCommunityToolkitMediaElement(isAndroidForegroundServiceEnabled: true)
        .Build();
}


