using System.Text.Json;
using Microsoft.UI.Xaml;

namespace YabWindows;

internal sealed partial class BrowserFixture
{
    private async Task RunHostingAsync(MainWindow window)
    {
        try
        {
            await WaitForAsync(() => window.Selection.Url == $"{origin}/hosting.html" &&
                                     window.Selection.Title == "Hosting fixture", "Hosting fixture navigation");
            WriteRuntimeEvidence(window.Page!);
            Signal("hosting.ready");
            while (true)
            {
                foreach (var request in Directory.EnumerateFiles(evidence, "hosting-*.request"))
                {
                    var page = window.Page!;
                    var raw = await page.ReadFixtureAsync("window.hostingState?.() ?? null");
                    var state = JsonSerializer.Deserialize<JsonElement>(raw);
                    var offset = page.View.TransformToVisual(null).TransformPoint(new(0, 0));
                    var scale = page.View.XamlRoot.RasterizationScale;
                    object? Point(string name)
                    {
                        if (state.ValueKind != JsonValueKind.Object)
                            return null;
                        var point = state.GetProperty(name);
                        return new
                        {
                            X = (int)Math.Round((offset.X + point[0].GetDouble()) * scale),
                            Y = (int)Math.Round((offset.Y + point[1].GetDouble()) * scale),
                        };
                    }

                    File.Delete(request);
                    var name = Path.GetFileNameWithoutExtension(request) + ".json";
                    Signal(name, JsonSerializer.Serialize(new
                    {
                        Input = Point("input"),
                        Reference = Point("reference"),
                        Row = window.HostingOfferRow(),
                        Theme = window.HostingTheme,
                        Scale = scale,
                        window.AddressText,
                        window.AddressFocused,
                        window.OfferTitles,
                        window.SelectedOffer,
                        Page = state,
                    }));
                }
                await Task.Delay(75);
            }
        }
        catch (Exception error)
        {
            Signal("failure.txt", error.ToString());
        }
    }
}

public sealed partial class MainWindow
{
    internal string HostingTheme => Root.ActualTheme.ToString();
    internal string? SelectedOffer => (OfferList.SelectedItem as FieldRow)?.Title;

    // Coordinates locate the native row even if the engine obscures it or UI Automation cannot see it.
    // The desktop verifier independently checks both actual pixels and pointer delivery at these coordinates.
    internal HostingBounds? HostingOfferRow()
    {
        if (!OfferPopup.IsOpen || OfferPopup.Child is not FrameworkElement popup ||
            OfferList.ContainerFromIndex(0) is not FrameworkElement row || row.ActualHeight <= 0)
            return null;

        var relative = row.TransformToVisual(popup).TransformPoint(new(0, 0));
        var scale = Root.XamlRoot.RasterizationScale;
        return new((int)Math.Round((OfferPopup.HorizontalOffset + relative.X) * scale),
                   (int)Math.Round((OfferPopup.VerticalOffset + relative.Y) * scale),
                   (int)Math.Round(row.ActualWidth * scale), (int)Math.Round(row.ActualHeight * scale));
    }

    internal sealed record HostingBounds(int X, int Y, int Width, int Height);
}
