using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace Eso.Studio.Tests;

public sealed class DriverlessExportLayoutTests
{
    private static readonly XNamespace Presentation =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void WholeExportButtonAndFooterExposeImgAndQcow2()
    {
        var document = Load("DriverlessExportWindow.xaml");

        var button = document.Descendants(Presentation + "Button")
            .Single(e => (string?)e.Attribute(Xaml + "Name") == "ExportWholeButton");
        Assert.Equal("导出整卷镜像", (string?)button.Attribute("Content"));

        string footer = document.Descendants(Presentation + "TextBlock")
            .Select(e => (string?)e.Attribute("Text"))
            .Where(t => t is not null)
            .Single(t => t!.StartsWith("整卷导出：", System.StringComparison.Ordinal))!;
        Assert.Contains("IMG/QCOW2", footer);
        Assert.Contains(".meta.json", footer);
        Assert.DoesNotContain("待实现", footer);
    }

    private static XDocument Load(string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string path = Path.Combine(
                directory.FullName, "src", "Eso.Studio", "Dialogs", fileName);
            if (File.Exists(path))
                return XDocument.Load(path);
            directory = directory.Parent;
        }
        throw new FileNotFoundException("找不到 XAML 源文件。", fileName);
    }
}
