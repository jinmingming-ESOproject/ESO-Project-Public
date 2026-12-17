using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace Eso.Studio.Tests;

public sealed class EsokeyLayoutTests
{
    private static readonly XNamespace Presentation =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void ExportDialog_LabelsUseDistinctGridRows()
    {
        var document = Load("EsokeyExportWindow.xaml");
        AssertLabelRow(document, "密钥文件密码", 0);
        AssertLabelRow(document, "确认密码", 1);
        AssertLabelRow(document, "保存位置", 2);
    }

    [Fact]
    public void OpenDialog_KeyIdAndPasswordUseDistinctGridRows()
    {
        var document = Load("EsokeyOpenWindow.xaml");
        AssertLabelRow(document, "key_id", 0);
        AssertLabelRow(document, "密钥文件密码", 1);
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

    private static void AssertLabelRow(XDocument document, string text, int expectedRow)
    {
        var element = document.Descendants(Presentation + "TextBlock")
            .Single(e => (string?)e.Attribute("Text") == text);
        Assert.Equal(expectedRow.ToString(), (string?)element.Attribute("Grid.Row") ?? "0");
    }
}
