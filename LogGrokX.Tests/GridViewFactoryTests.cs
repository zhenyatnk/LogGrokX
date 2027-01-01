using System;
using System.Linq;
using System.Reflection;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Controls;
using LogGrokX.Controls;
using LogGrokX.Controls.GridView;
using LogGrokX.Controls.TextRender;
using ColumnSettings = LogGrokX.Controls.ListControls.ColumnSettings;
using LogListView = LogGrokX.Controls.ListControls.ListView;
using LogGrokX.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests
{
    [TestClass]
    [DoNotParallelize]
    public class GridViewFactoryTests
    {
        [TestMethod]
        public void ReplacingViewSizesColumnsToFullHeadersImmediately()
        {
            RunOnSta(() =>
            {
                System.Windows.Controls.GridView CreateView(string regex)
                {
                    var meta = new LogMetaInformation(new LogFormat { Regex = regex });
                    var view = (System.Windows.Controls.GridView)GridViewFactory.CreateView(new LogGridModel(meta, new ColumnSettings()), null);
                    view.Columns.RemoveAt(0);
                    foreach (var column in view.Columns)
                    {
                        column.HeaderTemplate.Seal();
                        var model = (HeaderViewModel)((FrameworkElement)column.HeaderTemplate.LoadContent()).DataContext;
                        var label = new FrameworkElementFactory(typeof(TextBlock));
                        label.SetValue(TextBlock.TextProperty, model.FieldHeader);
                        column.HeaderTemplate = new DataTemplate { VisualTree = label };
                        var text = new FrameworkElementFactory(typeof(TextBlock));
                        text.SetValue(TextBlock.TextProperty, "x");
                        column.CellTemplate = new DataTemplate { VisualTree = text };
                    }
                    return view;
                }

                var list = new ListView { ItemsSource = new[] { "row" }, View = CreateView("^(?<Level>)(?<Message>)") };
                var window = new Window
                {
                    Content = list,
                    Width = 600,
                    Height = 200,
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    var view = CreateView("^(?<Time>)(?<Level>)(?<Context>)(?<Thread>)(?<Process>)(?<Source>)(?<Message>)");
                    list.View = view;
                    window.UpdateLayout();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                    foreach (var column in view.Columns)
                    {
                        var header = (FrameworkElement)column.HeaderTemplate.LoadContent();
                        header.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        Assert.IsGreaterThanOrEqualTo(header.DesiredSize.Width, column.ActualWidth);
                    }
                }
                finally { window.Close(); }
            });
        }

        private const string RegexPattern =
            @"^(?<Time>\d{4}-\d{2}-\d{2}\s[^\s]+)\s+(?<Level>[^\s]+)\s+(?<Thread>[^\s]+)\s+(?<Component>[^\s]+)\s+(?<Message>.*)$";

        private const string Source =
            "2024-01-15 08:32:11.482 INFO ThreadA Component1 hello world";

        [TestMethod]
        public void OneTimeCellContentStillFollowsDecodedText()
        {
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes("decoded message with enough text for detection"));
            var path = TestEnvironment.NewPath("encoded.log");
            File.WriteAllText(path, Source.Replace("hello world", encoded, StringComparison.Ordinal));

            MainWindowTests.RunWithDocument(path, 1, (_, _, panel) =>
            {
                var cell = WpfTest.Find<LogGridViewCell>(panel,
                    item => item.Content is LinePartViewModel part && part.OriginalText == encoded);
                var part = (LinePartViewModel)cell.Content;
                var text = WpfTest.Find<TextView>(cell);
                var original = text.TextModel;
                Assert.AreEqual(BindingMode.OneTime, cell.GetBindingExpression(ContentControl.ContentProperty).ParentBinding.Mode);
                part.IsBase64Decoded = true;
                WpfTest.Flush();
                Assert.AreNotSame(original, text.TextModel);
                Assert.AreSame(part.TextModel, text.TextModel);
                part.IsBase64Decoded = false;
                WpfTest.Flush();
                Assert.AreSame(original, text.TextModel);
            });
        }

        [TestMethod]
        [DataRow(double.NaN)]
        [DataRow(double.PositiveInfinity)]
        [DataRow(0.0)]
        [DataRow(-1.0)]
        public void CreateViewIgnoresIncompleteStoredWidths(double invalidWidth)
        {
            RunOnSta(() =>
            {
                var meta = new LogMetaInformation(new LogFormat { Regex = RegexPattern });
                var widths = Enumerable.Repeat(80.0, meta.FieldNames.Length + 2).ToArray();
                widths[2] = invalidWidth;

                var view = (System.Windows.Controls.GridView)GridViewFactory.CreateView(new LogGridModel(meta, new ColumnSettings()), widths);

                Assert.IsTrue(view.Columns.All(column => double.IsNaN(column.Width)));
            });
        }

        [TestMethod]
        public void MergedWidthsFollowFieldNamesWhenTheSchemaChanges()
        {
            WpfTest.Run(() =>
            {
                var settings = new ColumnSettings();
                var converter = new LogGridViewConverter();
                System.Windows.Controls.GridView CreateGrid(string regex)
                {
                    var meta = new LogMetaInformation(new LogFormat { Regex = regex });
                    using var model = new LogGridModel(meta, settings, hasSourceColumn: true);
                    return (System.Windows.Controls.GridView)converter.Convert(model, typeof(ViewBase), null!, CultureInfo.InvariantCulture);
                }

                settings.SetManualWidth("Time", 123);
                settings.SetManualWidth("Message", 345);
                var first = CreateGrid("^(?<Time>)(?<Message>)");
                Assert.AreEqual(123, first.Columns[3].Width);
                Assert.AreEqual(345, first.Columns[4].Width);

                var changed = CreateGrid("^(?<Level>)(?<Time>)(?<Message>)");
                Assert.IsTrue(double.IsNaN(changed.Columns[3].Width));
                Assert.AreEqual(123, changed.Columns[4].Width);
                Assert.AreEqual(345, changed.Columns[5].Width);
            });
        }

        [TestMethod]
        public void CreateViewAssignsContentTextProvider()
        {
            RunOnSta(() =>
            {
                var meta = new LogMetaInformation(new LogFormat { Regex = RegexPattern });
                var model = new LogGridModel(meta, new ColumnSettings());

                var view = (System.Windows.Controls.GridView)GridViewFactory.CreateView(model, null);

                Assert.AreEqual(meta.FieldNames.Length + 2, view.Columns.Count);

                var columns = view.Columns.Cast<LogGridViewColumn>().ToArray();

                Assert.IsNull(columns[0].ContentTextProvider);
                Assert.IsNotNull(columns[1].ContentTextProvider);

                for (var i = 0; i < meta.FieldNames.Length; i++)
                    Assert.IsNotNull(columns[i + 2].ContentTextProvider);

                Assert.IsFalse(columns[1].FitToContent);
                for (var i = 0; i < meta.FieldNames.Length; i++)
                    Assert.AreEqual(meta.FieldNames[i] == "Message", columns[i + 2].FitToContent);

                var line = CreateLine(meta);

                Assert.AreEqual("0", columns[1].ContentTextProvider!(line));
                Assert.AreEqual("ThreadA",
                    columns[2 + Array.IndexOf(meta.FieldNames, "Thread")].ContentTextProvider!(line));
                Assert.AreEqual("hello world",
                    columns[2 + Array.IndexOf(meta.FieldNames, "Message")].ContentTextProvider!(line));
            });
        }

        [TestMethod]
        [DataRow("ru")]
        [DataRow("de")]
        [DataRow("ja")]
        public void ColumnHeadersBindToRegexGroupNames(string language)
        {
            RunOnSta(() =>
            {
                var previous = CultureInfo.CurrentUICulture;
                try
                {
                    CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
                    var meta = new LogMetaInformation(new LogFormat { Regex = RegexPattern });
                    var expected = new[] { "Index" }.Concat(meta.FieldNames).ToArray();

                    for (var i = 0; i < expected.Length; i++)
                    {
                        var header = new LogGridViewHeader { DataContext = new HeaderViewModel(expected[i], null) };
                        var label = ((DockPanel)header.Content).Children.OfType<TextBlock>().Single();
                        var binding = label.GetBindingExpression(TextBlock.TextProperty).ParentBinding;
                        Assert.AreEqual(nameof(HeaderViewModel.FieldHeader), binding.Path.Path);
                        Assert.IsNull(binding.Converter);
                        Assert.AreEqual(expected[i], ((HeaderViewModel)header.DataContext).FieldHeader);
                    }
                }
                finally
                {
                    CultureInfo.CurrentUICulture = previous;
                }
            });
        }

        [TestMethod]
        public void OnlyMessageCellFollowsMessageGutterSetting()
        {
            RunOnSta(() =>
            {
                var meta = new LogMetaInformation(new LogFormat { Regex = RegexPattern });
                var view = (System.Windows.Controls.GridView)GridViewFactory.CreateView(
                    new LogGridModel(meta, new ColumnSettings()), null);
                var settings = new SettingsMonitor();
                using var displaySettings = new DisplaySettingsMonitor(TestServices.Inline, settings);
                var line = new LineViewModel(0, Source, new RegexBasedLineParser(meta), new Selection(),
                    new TransformationPerformer(Array.Empty<string>()), displaySettings);

                for (var columnIndex = 1; columnIndex < view.Columns.Count; columnIndex++)
                {
                    var presenter = new ContentPresenter { Content = line, ContentTemplate = view.Columns[columnIndex].CellTemplate };
                    presenter.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    var content = (FrameworkElement)VisualTreeHelper.GetChild(presenter, 0);
                    var cell = content as LogGridViewCell ?? (content is Grid grid
                        ? grid.Children.OfType<LogGridViewCell>().Single()
                        : null);
                    Assert.IsNotNull(cell);
                    foreach (var enabled in new[] { true, false, true })
                    {
                        settings.FoldingLayout.UseMessageGutter = enabled;
                        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                        Assert.AreEqual(enabled && columnIndex == 6, TextView.GetUseFixedFoldingGutter(cell),
                            $"Unexpected fixed-gutter setting on column {columnIndex}.");
                    }
                }
            });
        }

        private static LineViewModel CreateLine(LogMetaInformation meta, string source = Source)
        {
            var parser = new RegexBasedLineParser(meta);
            return new LineViewModel(0, source, parser, new Selection(),
                new TransformationPerformer(Array.Empty<string>()), TestServices.DisplaySettings);
        }

        [TestMethod]
        public void ContentFitDoesNotMeasureBeyondRenderedLineLimit()
        {
            RunOnSta(() =>
            {
                var meta = new LogMetaInformation(new LogFormat { Regex = "^(?<Message>.*)$" });
                using var model = new LogGridModel(meta, new ColumnSettings());
                var view = (System.Windows.Controls.GridView)GridViewFactory.CreateView(model, null);
                var source = new string('x', 20_000);
                var list = new LogListView
                {
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12,
                    ItemsSource = new[] { CreateLine(meta, source) },
                    View = view
                };

                var fit = typeof(LogListView).GetMethod("FitColumnsToContent", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(fit);
                Assert.AreEqual(true, fit.Invoke(list, new object[] { view }));

                Assert.IsTrue(new Typeface("Consolas").TryGetGlyphTypeface(out var typeface));
                var expected = GlyphLine.MeasureWidth(source.AsSpan(0, 8192), typeface, 12) + 16;
                Assert.AreEqual(expected, view.Columns[^1].Width, 0.001);
            });
        }

        [TestMethod]
        public void ContentFitDoesNotExtendMessageBeyondViewport()
        {
            RunOnSta(() =>
            {
                var meta = new LogMetaInformation(new LogFormat { Regex = "^(?<Message>.*)$" });
                using var model = new LogGridModel(meta, new ColumnSettings());
                var view = (System.Windows.Controls.GridView)GridViewFactory.CreateView(model, null);
                var list = new LogListView
                {
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12,
                    ItemsSource = new[] { CreateLine(meta, new string('x', 20_000)) },
                    View = view
                };
                list.Measure(new Size(600, 100));
                list.Arrange(new Rect(0, 0, 600, 100));

                var fit = typeof(LogListView).GetMethod("FitColumnsToContent", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(fit);
                Assert.AreEqual(true, fit.Invoke(list, new object[] { view }));

                Assert.AreEqual(600, list.ActualWidth);
                Assert.IsLessThanOrEqualTo(600, view.Columns[^1].Width);
            });
        }

        [TestMethod]
        [DataRow("Message")]
        [DataRow("message")]
        [DataRow("Text")]
        [DataRow("text")]
        public void ContentSamplingIsLimitedToMessageAndText(string textField)
        {
            RunOnSta(() =>
            {
                var meta = new LogMetaInformation(new LogFormat { Regex = $"^(?<Time>)(?<Level>)(?<{textField}>.*)$" });
                using var model = new LogGridModel(meta, new ColumnSettings());
                var view = (System.Windows.Controls.GridView)GridViewFactory.CreateView(model, null);
                var fitted = view.Columns.Cast<LogGridViewColumn>().Where(column => column.FitToContent).ToArray();
                Assert.AreEqual(1, fitted.Length);
                fitted[0].HeaderTemplate.Seal();
                var header = (FrameworkElement)fitted[0].HeaderTemplate.LoadContent();
                Assert.AreEqual(textField, ((HeaderViewModel)header.DataContext).FieldHeader);
            });
        }

        [TestMethod]
        [DataRow("en", "Filter column")]
        [DataRow("ru", "Фильтр столбца")]
        [DataRow("de", "Spalte filtern")]
        [DataRow("fr", "Filtrer la colonne")]
        [DataRow("es", "Filtrar columna")]
        [DataRow("ja", "列のフィルター")]
        [DataRow("pl", "Filtruj kolumnę")]
        [DataRow("pt-BR", "Filtrar coluna")]
        public void ColumnFilterToolTipAndAutomationNameUseSelectedLanguage(string language, string expected)
        {
            RunOnSta(() =>
            {
                var previous = CultureInfo.CurrentUICulture;
                try
                {
                    CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
                    var header = new LogGridViewHeader { DataContext = new HeaderViewModel("Level", null) };
                    var button = (ToggleButton)header.FindName("CategoriesSearchButton");
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

                    Assert.AreEqual(expected, button.ToolTip);
                    Assert.AreEqual(expected, AutomationProperties.GetName(button));
                }
                finally
                {
                    CultureInfo.CurrentUICulture = previous;
                }
            });
        }

        private static void RunOnSta(Action action)
        {
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    error = e;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error != null)
                ExceptionDispatchInfo.Capture(error).Throw();
        }
    }
}
