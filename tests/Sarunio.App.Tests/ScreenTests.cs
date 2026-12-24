using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Sarunio.App.Controls;
using Sarunio.App.ViewModels;
using Sarunio.App.Views;
using Sarunio.Core;
using Sarunio.Core.Setup;
using Sarunio.Core.Tests;

namespace Sarunio.App.Tests;

/// <summary>
/// The real screens, without a window. Every visit makes a new page, and the one before stays in memory for a while with
/// its bindings to the same view model. So two of a kind must get along.
/// </summary>
public sealed class ScreenTests(ScreenTests.Screens screens) : IClassFixture<ScreenTests.Screens>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Chat_OpensAgain_WhileTheScreenBeforeIsStillThere(bool isOther) => screens.Run(() =>
    {
        screens.Count(() => App.Chat.PictureIsOther = isOther);
        var changes = screens.Count(() =>
        {
            var pages = new[] { Open<ChatView>(), Open<ChatView>(), Open<ChatView>() };
            Assert.All(pages, p => Assert.Equal([!isOther, isOther], ListChoices(p)));
        });

        Assert.Equal((0, isOther), (changes, App.Chat.PictureIsOther));
    });

    [Fact]
    public void Chat_ChangesThePictureChoice_OnEveryScreenThatIsStillThere() => screens.Run(() =>
    {
        screens.Count(() => App.Chat.PictureIsOther = false);
        var (before, now) = (Open<ChatView>(), Open<ChatView>());
        foreach (var isOther in new[] { true, false, true })
        {
            // As a click does it.
            Assert.NotEqual(0, screens.Count(() => FindChoices(now)[isOther ? 1 : 0].IsChecked = true));
            Wait();

            Assert.Equal(isOther, App.Chat.PictureIsOther);
            Assert.Equal([!isOther, isOther], ListChoices(now));
            Assert.Equal([!isOther, isOther], ListChoices(before));
        }
    });

    /// <summary>Opening a screen only shows what there is. A page that writes something back can start a quarrel with the one before it.</summary>
    [Fact]
    public void EveryScreen_ChangesNothing_WhenItOpensAgain() => screens.Run(() =>
    {
        Func<Page>[] all = [Open<ChatView>, Open<CharacterEditorView>, Open<ModelLibraryView>, Open<SettingsView>, Open<FirstRunView>, Open<PastConversationsView>, Open<DebugView>, Open<HelpView>];
        foreach (var open in all)
        {
            var pages = new List<Page>();
            var changes = screens.Count(() => pages.AddRange([open(), open(), open()]));
            Assert.Equal($"0 changes from {pages[0].GetType().Name}", $"{changes} changes from {pages[0].GetType().Name}");
        }
    });

    [Fact]
    public void Setup_KeepsOneSetChosen_WhileTheScreenBeforeIsStillThere() => screens.Run(() =>
    {
        // As the view model does it.
        List<StarterSetViewModel> sets = [];
        void Choose(StarterSetViewModel chosen) => sets.ForEach(s => s.IsChosen = s == chosen);
        sets.AddRange(new[] { "small", "large" }.Select(id => new StarterSetViewModel(new StarterSet { Id = id, Name = id, Models = [] }, [], false, Choose, new HashSet<string>())));
        sets[0].IsChosen = true;
        var pages = new[] { new FirstRunView(), new FirstRunView(), new FirstRunView() };
        foreach (var page in pages)
        {
            page.DataContext = new { Sets = sets };
            page.Measure(new Size(1000, 4000));
            page.Arrange(new Rect(0, 0, 1000, 4000));
            Wait();
        }

        foreach (var chosen in new[] { 0, 1, 0 })
        {
            FindShown<RadioButton>(pages[^1])[chosen].IsChecked = true;
            Wait();

            Assert.Equal([chosen == 0, chosen == 1], sets.Select(s => s.IsChosen));
            Assert.All(pages, p => Assert.Equal([chosen == 0, chosen == 1], FindShown<RadioButton>(p).Select(c => c.IsChecked == true)));
        }
    });

    [Fact]
    public void Navigation_LetsGoOfTheScreensThatWereLeft() => screens.Run(() =>
    {
        var navigation = new ScreenNavigation { PaneDisplayMode = Wpf.Ui.Controls.NavigationViewPaneDisplayMode.LeftFluent, Transition = Wpf.Ui.Animations.Transition.None };
        navigation.Measure(new Size(1000, 800));
        navigation.Arrange(new Rect(0, 0, 1000, 800));
        var pages = Visit(navigation);
        for (var i = 0; i < 3; i++)
        {
            Wait();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        // The one that is open, and at most the one before it.
        Assert.Equal(12, pages.Count);
        Assert.InRange(pages.Count(p => p.IsAlive), 1, 2);
        GC.KeepAlive(navigation);
    });

    /// <summary>A method of its own, so no variable keeps a page.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> Visit(ScreenNavigation navigation)
    {
        var pages = new List<WeakReference>();
        navigation.Navigated += (_, e) => pages.Add(new WeakReference(e.Page));
        for (var i = 0; i < 4; i++)
        {
            foreach (var screen in new[] { typeof(ChatView), typeof(ModelLibraryView), typeof(HelpView) })
            {
                Assert.True(navigation.Navigate(screen));
                Wait();
            }
        }

        return pages;
    }

    /// <summary>The box under the terms works only once their end was on the screen.</summary>
    [Fact]
    public void Terms_CountAsRead_OnlyAtTheirEnd() => screens.Run(() =>
    {
        var page = Open<HelpView>();
        void Lay()
        {
            page.Measure(new Size(900, 700));
            page.Arrange(new Rect(0, 0, 900, 700));
            page.UpdateLayout();
            Wait();
        }

        Lay();
        var terms = (Expander)page.FindName("Terms");
        var text = (ScrollViewer)page.FindName("TermsText");
        Assert.Equal((false, false), (terms.IsExpanded, App.Terms.HasRead));

        terms.IsExpanded = true;
        Lay();
        var box = Assert.Single(FindShown<CheckBox>(terms));
        Assert.True(text.ScrollableHeight > 100);
        Assert.Equal((false, false, false), (App.Terms.HasRead, box.IsEnabled, box.IsChecked));

        text.ScrollToVerticalOffset(text.ScrollableHeight / 2);
        Lay();
        Assert.False(App.Terms.HasRead);

        text.ScrollToEnd();
        Lay();
        Assert.Equal((true, true, false), (App.Terms.HasRead, box.IsEnabled, box.IsChecked));
    });

    /// <summary>The message about it would wait for a click, and the test with it.</summary>
    [Fact]
    public void UnexpectedError_FailsTheTest_InsteadOfWaitingForAClick()
    {
        var problem = Assert.Throws<InvalidOperationException>(() => screens.Run(() =>
        {
            _ = Dispatcher.CurrentDispatcher.BeginInvoke(() => throw new NotSupportedException("Nobody expected this."));
            Wait();
        }));

        Assert.Equal("Nobody expected this.", Assert.IsType<NotSupportedException>(problem.InnerException).Message);

        // It is told once, and the next test starts without it.
        screens.Run(Wait);
    }

    private static T Open<T>()
        where T : Page, new()
    {
        var page = new T();
        Wait();
        return page;
    }

    /// <summary>Until every binding has its value.</summary>
    private static void Wait() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    private static bool[] ListChoices(Page page) => [.. FindChoices(page).Select(c => c.IsChecked == true)];

    private static List<T> FindShown<T>(DependencyObject parent)
        where T : DependencyObject =>
        [.. Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent)).Select(i => VisualTreeHelper.GetChild(parent, i)).SelectMany(c => c is T found ? [found] : FindShown<T>(c))];

    private static List<RadioButton> FindChoices(DependencyObject parent) =>
        [.. LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>().SelectMany(c => c is RadioButton choice ? [choice] : FindChoices(c))];

    /// <summary>The app on a thread of its own. There can be only one in a process, and its screens live on its thread.</summary>
    public sealed class Screens : IDisposable
    {
        /// <summary>More changes than any screen makes by itself. The stack holds a few hundred of them inside each other.</summary>
        private const int Endless = 100;

        private readonly TestModelFiles _files = new();
        private readonly TaskCompletionSource<Dispatcher> _dispatcher = new();
        private readonly ConcurrentQueue<Exception> _problems = new();
        private readonly Thread _thread;
        private int _changes;

        public Screens()
        {
            AppFolders.UseRoot(_files.Folder);
            _thread = new Thread(() =>
            {
                try
                {
                    new App { ShutdownMode = ShutdownMode.OnExplicitShutdown, TestProblem = _problems.Enqueue }.InitializeComponent();
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

                    // Before there is any page: the bindings of a page would hear of a change first, and never let it get here.
                    foreach (var shown in new INotifyPropertyChanged[] { App.Chat, App.Characters, App.Models, App.Settings, App.FirstRun, App.PastConversations, App.Debug })
                    {
                        shown.PropertyChanged += OnChanged;
                    }
                }
                catch (Exception problem)
                {
                    // Every test tells it. Uncaught it would end the whole test run.
                    _dispatcher.SetException(problem);
                    return;
                }

                _dispatcher.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            })
            {
                // A screen that is stuck must not keep the test program open.
                IsBackground = true,
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        /// <summary>Runs a test on the thread of the screens. It also fails with an error that came up beside it.</summary>
        public void Run(Action test)
        {
            var running = _dispatcher.Task.GetAwaiter().GetResult().InvokeAsync(test).Task;
            var hasEnded = Task.WaitAny([running], TimeSpan.FromSeconds(60)) == 0;
            var problems = new List<Exception>();
            while (_problems.TryDequeue(out var problem))
            {
                problems.Add(problem);
            }

            if (problems.Count > 0)
            {
                if (running.Exception?.InnerException is { } failure)
                {
                    problems.Add(failure);
                }

                throw new InvalidOperationException("Something went wrong on the thread of the screens.", problems.Count == 1 ? problems[0] : new AggregateException(problems));
            }

            if (!hasEnded)
            {
                throw new TimeoutException("The screens did not answer within a minute.");
            }

            running.GetAwaiter().GetResult();
        }

        /// <summary>How often the view models of the screens change meanwhile.</summary>
        public int Count(Action action)
        {
            _changes = 0;
            action();
            return _changes;
        }

        /// <summary>Stops an endless loop before the stack is full. That would end the whole test run without a word.</summary>
        private void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (++_changes >= Endless)
            {
                // Bindings pass over most exceptions and would go on. This is one of the few they let through.
                throw new System.Security.SecurityException("The screens change each other without an end.");
            }
        }

        public void Dispose()
        {
            if (_dispatcher.Task.IsCompletedSuccessfully)
            {
                _dispatcher.Task.Result.BeginInvokeShutdown(DispatcherPriority.Send);
            }

            _thread.Join(TimeSpan.FromSeconds(10));
            _files.Dispose();
        }
    }
}
