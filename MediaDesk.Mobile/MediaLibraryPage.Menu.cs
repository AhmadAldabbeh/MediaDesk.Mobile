namespace MediaDesk.Mobile;

internal sealed partial class MediaLibraryPage
{
    private readonly ScrollView _drawer = new()
    {
        IsVisible = false, ZIndex = 7, FlowDirection = FlowDirection.LeftToRight,
        HorizontalOptions = LayoutOptions.End, WidthRequest = 250
    };
    // Keep the outside-tap target hit-testable without obscuring the current page.
    private readonly Button _drawerBackdrop = new()
    {
        IsVisible = false, ZIndex = 6, Opacity = 0.02,
        BackgroundColor = Colors.Transparent, BorderWidth = 0,
        Padding = 0, HorizontalOptions = LayoutOptions.Fill, VerticalOptions = LayoutOptions.Fill
    };
    private Button _menuButton = null!;

    private void AddDrawer()
    {
        _drawerBackdrop.Clicked += (_, _) => SetDrawerVisible(false);
        AutomationProperties.SetIsInAccessibleTree(_drawerBackdrop, false);
        _root.Add(_drawerBackdrop, 0, 0);
        Grid.SetRowSpan(_drawerBackdrop, 4);
        _drawer.Content = _navigation;
        _root.Add(_drawer, 0, 1);
        Grid.SetRowSpan(_drawer, 3);
    }

    private void SetDrawerVisible(bool visible)
    {
        _drawerBackdrop.IsVisible = visible;
        _drawer.IsVisible = visible;
    }

    private Button AddMenuAction(string symbol, string title, Func<Task> command, bool active = false)
    {
        var button = MakeButton($"{symbol}   {title}", () =>
        {
            SetDrawerVisible(false);
            return command();
        }, active);
        IconHelp(button, title);
        _navigation.Children.Add(button);
        return button;
    }

    private static void IconHelp(Button button, string description)
    {
        SemanticProperties.SetDescription(button, description);
        ToolTipProperties.SetText(button, description);
#if ANDROID
        button.HandlerChanged += (_, _) =>
        {
            if (button.Handler?.PlatformView is global::Android.Views.View view)
                view.TooltipText = ToolTipProperties.GetText(button) as string;
        };
        if (button.Handler?.PlatformView is global::Android.Views.View existing)
            existing.TooltipText = description;
#endif
    }
}



