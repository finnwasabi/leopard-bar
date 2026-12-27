namespace LeopardBar.Render;

/// <summary>Canvas geometry shared by the agent and the editor preview.</summary>
public static class PanelCanvas
{
    /// <summary>Landscape design size. The panel reports its real size in getInfo; code must not rely on this constant for I/O.</summary>
    public const int DesignWidth = 1920;

    public const int DesignHeight = 462;
}
