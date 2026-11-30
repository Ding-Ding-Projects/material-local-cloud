using System.IO;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>A drop-in Export button for any table: pick a format, pick a file, save.</summary>
public static class ExportAttach
{
    public static Button Button(string tableName, Func<(IReadOnlyList<string> Headers, IReadOnlyList<string[]> Rows)> source, PageContext context)
    {
        var button = Ui.Action(Loc.T("exp.export"), () => { }, "Outlined", 0xe14d, Loc.T("exp.export") + ": " + tableName);
        button.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = button };
            foreach (var f in TableExporter.Formats)
            {
                var format = f;
                var item = new MenuItem { Header = format };
                item.Click += (_, _) => Save(tableName, format, source(), context);
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };
        return button;
    }

    public static void Save(string tableName, string format, (IReadOnlyList<string> Headers, IReadOnlyList<string[]> Rows) data, PageContext context)
    {
        var path = FeatureUi.PickSave(tableName + "." + TableExporter.Extension(format), format + "|*." + TableExporter.Extension(format));
        if (path is null) return;
        try
        {
            File.WriteAllBytes(path, TableExporter.Render(format, tableName, data.Headers, data.Rows, DateTimeOffset.Now));
            context.Notify(Loc.T("exp.saved", path), "info");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { context.Notify(Loc.T("exp.failed", e.Message), "error"); }
    }
}
