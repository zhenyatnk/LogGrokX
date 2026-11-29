#nullable enable
using System.ComponentModel;
using System.Runtime.InteropServices;
using LogGrokX.Localization;
using LogGrokX.Platform;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class WpfClipboardTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NativeClipboardFailureShowsOneLocalizedWarning(bool isComFailure)
    {
        ExternalException error = isComFailure ? new COMException("Clipboard is busy") : new Win32Exception(5);
        var writes = 0;
        var warnings = 0;
        WpfClipboard.SetText("selected text", text =>
        {
            Assert.AreEqual("selected text", text);
            writes++;
            throw error;
        }, (message, title) =>
        {
            warnings++;
            Assert.AreEqual(Strings.Format("ClipboardCopyFailed", error.Message), message);
            Assert.AreEqual(Strings.Get("Copy"), title);
        });

        Assert.AreEqual(1, writes);
        Assert.AreEqual(1, warnings);
    }

    [TestMethod]
    public void SuccessfulCopyWritesTextWithoutWarning()
    {
        const string text = "log line\r\nи вторая строка";
        string? written = null;

        WpfClipboard.SetText(text, value => written = value,
            (_, _) => Assert.Fail("Successful copying should not show a warning."));

        Assert.AreEqual(text, written);
    }
}
