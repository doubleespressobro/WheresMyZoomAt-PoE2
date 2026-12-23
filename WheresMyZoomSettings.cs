using ExileCore2.Shared.Interfaces;
using ExileCore2.Shared.Nodes;
using ExileCore2.Shared.Attributes;

namespace WheresMyZoomAt;

public class WheresMyZoomAtSettings : ISettings
{
    public ToggleNode Enable { get; set; } = new ToggleNode(false);

    [Menu("Zoom")]
    public ZoomMenu ZoomMenu { get; set; } = new ZoomMenu();

    [Menu("Brightness")]
    public QOLMenu QOLMenu { get; set; } = new QOLMenu();

    [Menu("Maphack")]
    public MaphackMenu MaphackMenu { get; set; } = new MaphackMenu();
}

[Submenu(CollapsedByDefault = false)]
public class ZoomMenu
{
    [Menu("Enable Zoom", "Allows you to zoom the game out further than usual.")]
    public ButtonNode EnableZoom { get; set; } = new ButtonNode();
    [Menu("Disable Zoom")]
    public ButtonNode DisableZoom { get; set; } = new ButtonNode();
    [Menu("Enable Unzoom on startup", "Automatically enable Zoom on startup.")]
    public ToggleNode EnableZoomAtLaunch { get; set; } = new ToggleNode(false);

    [Menu("Enable Fast Zoom", "Zooms in/out faster with scroll wheel.")]
    public ButtonNode EnableFastZoom { get; set; } = new ButtonNode();
    [Menu("Disable Fast Zoom")]
    public ButtonNode DisableFastZoom { get; set; } = new ButtonNode();
    [Menu("Enable Fast Zoom on startup", "Automatically enable Fast Zoom on startup.")]
    public ToggleNode EnableFastZoomAtLaunch { get; set; } = new ToggleNode(false);
}

[Submenu(CollapsedByDefault = false)]
public class QOLMenu
{
    [Menu("Enable Brightness")]
    public ButtonNode EnableBrightness { get; set; } = new ButtonNode();
    [Menu("Disable Brightness")]
    public ButtonNode DisableBrightness { get; set; } = new ButtonNode();
    [Menu("Light Radius", "Game default is 800.")]
    public RangeNode<float> LightRadius { get; set; } = new RangeNode<float>(10000f, 800f, 20000f);
    [Menu("Enable Brightness on startup")]
    public ToggleNode EnableBrightnessAtLaunch { get; set; } = new ToggleNode(false);
}

[Submenu(CollapsedByDefault = false)]
public class MaphackMenu
{
    [Menu("Enable Maphack")]
    public ButtonNode EnableMaphack { get; set; } = new ButtonNode();
    [Menu("Disable Maphack")]
    public ButtonNode DisableMaphack { get; set; } = new ButtonNode();
    [Menu("Enable Maphack on startup")]
    public ToggleNode EnableMaphackAtLaunch { get; set; } = new ToggleNode(false);
}
