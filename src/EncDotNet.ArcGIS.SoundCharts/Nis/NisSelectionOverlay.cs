using ArcGIS.Core.CIM;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Mapping;

namespace EncDotNet.SoundCharts.Nis;

/// <summary>
/// Draws the NIS features selected in the editing view over a NIS preview's
/// chart, as graphic overlays in the preview's view, in Pro's selection cyan.
/// The chart is tiles, so it can't show Pro's selection itself.
/// </summary>
internal sealed class NisSelectionOverlay
{
    private readonly List<IDisposable> _overlays = [];

    /// <summary>Gets how many shapes the overlay draws now.</summary>
    public int Count => _overlays.Count;

    /// <summary>Replaces the overlay with <paramref name="shapes"/> in <paramref name="view"/>. Call on the MCT.</summary>
    /// <param name="view">The preview's map view.</param>
    /// <param name="shapes">The selected features' shapes, in the view's spatial reference.</param>
    public void ShowOnMct(MapView view, IReadOnlyList<Geometry> shapes)
    {
        ClearOnMct();
        foreach (var shape in shapes)
        {
            _overlays.Add(view.AddOverlay(shape, SymbolFor(shape).MakeSymbolReference()));
        }
    }

    /// <summary>Removes the overlay. Call on the MCT.</summary>
    public void ClearOnMct()
    {
        foreach (var overlay in _overlays)
        {
            overlay.Dispose();
        }

        _overlays.Clear();
    }

    private static CIMSymbol SymbolFor(Geometry shape)
    {
        // Pro's selection cyan, as Object information's highlight. Areas are
        // outlined only and points are translucent, so the chart's own
        // symbols stay readable under the selection.
        var colour = ColorFactory.Instance.CreateRGBColor(0, 255, 255);
        return shape switch
        {
            Polygon => SymbolFactory.Instance.ConstructPolygonSymbol(
                ColorFactory.Instance.CreateRGBColor(0, 0, 0, 0),
                SimpleFillStyle.Null,
                SymbolFactory.Instance.ConstructStroke(colour, 2.5)),
            Polyline => SymbolFactory.Instance.ConstructLineSymbol(colour, 3.0),
            _ => SymbolFactory.Instance.ConstructPointSymbol(
                ColorFactory.Instance.CreateRGBColor(0, 255, 255, 45),
                16.0,
                SimpleMarkerStyle.Circle),
        };
    }
}
