using System.Globalization;
using System.Windows;
using ArcGIS.Desktop.Framework.Contracts;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;
using EncDotNet.SoundCharts.Logging;
using EncDotNet.SoundCharts.Nis;
using EncDotNet.SoundCharts.Resources;
using MessageBox = ArcGIS.Desktop.Framework.Dialogs.MessageBox;

namespace EncDotNet.SoundCharts;

/// <summary>
/// <b>Preview NIS as Chart</b> (<c>SoundCharts_PreviewNis</c> in Config.daml,
/// on the SoundCharts tab and a feature layer's context menu): draws the S-57
/// Nautical Information System that the selected feature layer reads as a
/// SoundCharts chart, which follows edits to it.
/// </summary>
internal sealed class PreviewNisButton : Button
{
    protected override async void OnClick()
    {
        if (MapView.Active is not { } view
            || view.GetSelectedLayers().OfType<FeatureLayer>().FirstOrDefault() is not { } layer)
        {
            return;
        }

        var progress = new ProgressDialog(Strings.Nis_ProgressReading);
        progress.Show();
        try
        {
            var (outcome, warnings) = await NisPreviewManager.Instance.StartAsync(view, layer);
            progress.Hide();
            var problems = (outcome?.Failures ?? []).Concat(warnings).ToList();
            if (problems.Count > 0)
            {
                Show(string.Join(Environment.NewLine, problems), MessageBoxImage.Warning);
            }
        }
        catch (NisPreviewException ex)
        {
            progress.Hide();
            AddInLog.Write(LogLevel.Warning, $"Preview NIS as Chart: {ex.Message}");
            Show(ex.Message, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            // The boundary with Pro: log rather than let the exception reach Pro.
            progress.Hide();
            AddInLog.Write(LogLevel.Error, $"Preview NIS as Chart failed: {ex}");
            Show(string.Format(CultureInfo.CurrentCulture, Strings.Nis_Failed, ex.Message), MessageBoxImage.Error);
        }
        finally
        {
            progress.Dispose();
        }
    }

    private static void Show(string message, MessageBoxImage image)
        => MessageBox.Show(message, Strings.Nis_Title, MessageBoxButton.OK, image);
}
