using Microsoft.Maui.Handlers;

namespace PKForge.App.Pokemon3D;

/// <summary>Connects <see cref="Pokemon3DView"/> to its Android view.</summary>
internal sealed class Pokemon3DViewHandler : ViewHandler<Pokemon3DView, Pokemon3DNativeView>
{
    public static readonly IPropertyMapper<Pokemon3DView, Pokemon3DViewHandler> Mapper =
        new PropertyMapper<Pokemon3DView, Pokemon3DViewHandler>(ViewHandler.ViewMapper)
        {
            [nameof(Pokemon3DView.Model)] = (handler, view) => handler.PlatformView.SetModel(view.Model),
            [nameof(Pokemon3DView.Paused)] = (handler, view) => handler.PlatformView.SetPaused(view.Paused),
        };

    public Pokemon3DViewHandler() : base(Mapper) { }

    protected override Pokemon3DNativeView CreatePlatformView() => new(Context);

    protected override void ConnectHandler(Pokemon3DNativeView platformView)
    {
        base.ConnectHandler(platformView);
        VirtualView.ReactRequested += OnReact;
        platformView.Failed += OnFailed;
    }

    protected override void DisconnectHandler(Pokemon3DNativeView platformView)
    {
        VirtualView.ReactRequested -= OnReact;
        platformView.Failed -= OnFailed;
        platformView.Release();
        base.DisconnectHandler(platformView);
    }

    private void OnReact(object? sender, EventArgs e) => PlatformView.React();

    private void OnFailed() => VirtualView.RaiseFailed();
}
