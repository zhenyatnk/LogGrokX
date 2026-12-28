#nullable enable
using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ConfirmationWindowTests
{
    [TestMethod]
    [DataRow(ApplicationTheme.Light)]
    [DataRow(ApplicationTheme.Dark)]
    public void ShowsTextsAndKeepsCancelAsTheDefaultAction(ApplicationTheme theme) => RunOnSta(() =>
    {
        var dialog = CreateDialog(theme);

        ShowAndRun(dialog, () =>
        {
            Assert.AreEqual("Title", dialog.Title);
            Assert.AreEqual("Discard changes?", dialog.MessageText.Text);
            Assert.AreEqual("Discard", dialog.ConfirmButton.Content);
            Assert.IsTrue(dialog.CancelButton.IsDefault);
            Assert.IsTrue(dialog.CancelButton.IsCancel);
            Assert.IsFalse(dialog.ConfirmButton.IsDefault);
            Assert.AreSame(dialog.FindResource("ApplicationBackgroundBrush"), dialog.Background);
            Assert.IsTrue(dialog.ActualHeight < 200, $"Unexpected empty space: height {dialog.ActualHeight}.");
            dialog.Close();
        });
    });

    [TestMethod]
    [DataRow("confirm", true)]
    [DataRow("cancel", false)]
    [DataRow("close", false)]
    public void OwnerClosesOnlyAfterConfirmation(string action, bool expectedClosed) => RunOnSta(() =>
    {
        var owner = new Window
        {
            Left = -10000,
            Top = -10000,
            Width = 300,
            Height = 200,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        var closed = false;
        var ask = true;
        owner.Closed += (_, _) => closed = true;
        owner.Closing += (_, args) =>
        {
            if (!ask)
                return;
            var dialog = CreateDialog(ApplicationTheme.Light);
            dialog.Owner = owner;
            args.Cancel = ShowAndRun(dialog, () =>
            {
                switch (action)
                {
                    case "confirm": Click(dialog.ConfirmButton); break;
                    case "cancel": Click(dialog.CancelButton); break;
                    default: dialog.Close(); break;
                }
            }) != true;
        };
        owner.Show();

        owner.Close();

        Assert.AreEqual(expectedClosed, closed);
        ask = false;
        if (!closed)
            owner.Close();
    });

    private static ConfirmationWindow CreateDialog(ApplicationTheme theme)
    {
        var dialog = new ConfirmationWindow("Title", "Discard changes?", "Discard")
        {
            Left = -10000,
            Top = -10000,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        dialog.Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = theme });
        dialog.Resources.MergedDictionaries.Add(new ControlsDictionary());
        return dialog;
    }

    private static bool? ShowAndRun(ConfirmationWindow dialog, Action action)
    {
        Exception? error = null;
        dialog.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            try { action(); }
            catch (Exception exception)
            {
                error = exception;
                dialog.Close();
            }
        });
        var result = dialog.ShowDialog();
        if (error != null)
            throw new AssertFailedException(error.Message, error);
        return result;
    }

    // ButtonBase.OnClick is what mouse, keyboard and IsCancel/IsDefault handling run.
    private static void Click(ButtonBase button) =>
        typeof(ButtonBase).GetMethod("OnClick", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.Invoke(button, null);

    private static void RunOnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { error = exception; }
            finally
            {
                // The title bar unsubscribes from theme changes when it is unloaded.
                WpfTest.Flush();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(30)), "The dialog did not close.");
        if (error != null)
            throw error;
    }
}
