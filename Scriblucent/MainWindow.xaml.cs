using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.Icons;
using Scriblucent.Controls;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using Scriblucent.ViewModels;
using Scriblucent.Views;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Linq;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

using System.Windows.Threading;
using System.Windows.Interop;
using System.Windows.Markup;

namespace Scriblucent
{
    public partial class MainWindow : Window
    {
        private const int WmSettingChange = 0x001A;

        private const double TopSearchExpandedWidth = 320;
        private bool _isTopSearchPanelOpen;
        private const double ClearSearchButtonWidth = 22;
        private const double ClearSearchButtonMargin = 4;
        private bool _clearSearchButtonShown;
        private const string DashboardFlashcards = "Flashcards";
        private const string DashboardQuizzes = "Quizzes";

        private MainViewModel? _observedViewModel;
        private string _lastActiveDashboard = string.Empty;
        private bool _dashboardTransitionActive;

        internal bool IsDashboardTransitionActive => _dashboardTransitionActive;

        private readonly HashSet<FrameworkElement> _emptyDashboardEnterScheduled = new();
        private bool _dashboardPresenceHandlersAttached;
        private bool _dashboardLayoutRefreshQueued;
        private EditorWorkspaceService? _editorWorkspace;
        public EditorWorkspaceService EditorWorkspace => _editorWorkspace ??= new EditorWorkspaceService(this);
        /// <summary>The document whose card the button went down on, and where in the window;
        /// null once let go or dragged. Only a card's own press opens or drags it.</summary>
        private (object Listing, Point InWindow)? _dashboardListingPress;


        private ColumnDefinition? SidebarColumnElement => FindName("SidebarColumn") as ColumnDefinition;
        private FrameworkElement? SidebarChromeElement => FindName("SidebarChrome") as FrameworkElement;

        private bool _startupDataInitialized;
        private readonly Models.AppSettings? _startupSettings;

        public MainWindow(Models.AppSettings? startupSettings = null)
        {
            _startupSettings = startupSettings;
            Scriblucent.Services.StartupProbe.Mark("windowCtorStart");
            InitializeComponent();
            AddHandler(CalendarPlannerView.RequestEvent, new EventHandler<CalendarPlannerRequestEventArgs>(CalendarPlanner_Request));
            Scriblucent.Services.StartupProbe.Mark("windowInit");
            Scriblucent.Services.WindowThemeService.Register(this);
            ApplyCurrentLanguage();
            LocalizationService.CultureChanged += LocalizationService_CultureChanged;
            Loaded += MainWindow_Loaded;
            ContentRendered += MainWindow_ContentRendered;
            Unloaded += MainWindow_Unloaded;
            Closed += (_, _) => (DataContext as MainViewModel)?.CancelPendingDashboardLoads();
            AttachDashboardPresenceHandlers();
            StateChanged += MainWindow_StateChanged;
            DataContextChanged += MainWindow_DataContextChanged;
            PreviewKeyDown += DashboardSelection_PreviewKeyDown;
            SidebarContentStage.PreviewMouseDown += DashboardItem_MiddleDown;
            SidebarContentStage.PreviewMouseUp += DashboardItem_MiddleUp;
            InitializeShellViewModel();
            InitializeUpdateNotifications((Application.Current as App)?.Updates);
            Scriblucent.Services.StartupProbe.Mark("windowShellVm");

            // Startup probe: the first rendered frame marks the dashboard's first layout.
            CompositionTarget.Rendering += StartupProbeFirstFrame;
        }

        private static void StartupProbeFirstFrame(object? sender, EventArgs e)
        {
            CompositionTarget.Rendering -= StartupProbeFirstFrame;
            Scriblucent.Services.StartupProbe.Mark("firstLayout");
        }

        private void InitializeShellViewModel()
        {
            if (DataContext is MainViewModel)
                return;

            var viewModel = new MainViewModel(
                _startupSettings,
                loadPersistedContent: false,
                applyThemeAndCulture: false);
            DataContext = viewModel;
            SetDashboardViewImmediate(viewModel.ActiveDashboard);
            _lastActiveDashboard = viewModel.ActiveDashboard;
            ApplySectionStateImmediately();
        }

        private void MainWindow_ContentRendered(object? sender, EventArgs e)
        {
            ContentRendered -= MainWindow_ContentRendered;
            InitializeStartupData();
        }

        private void InitializeStartupData()
        {
            if (_startupDataInitialized)
                return;

            _startupDataInitialized = true;
            Dispatcher.BeginInvoke(() =>
            {
                Scriblucent.Services.ActivityTracker.Initialize();

                if (DataContext is MainViewModel viewModel)
                    viewModel.LoadPersistedContent();
            }, DispatcherPriority.Background);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            if (PresentationSource.FromVisual(this) is HwndSource source)
                source.AddHook(WndProc);
        }

        // Owned windows (Note Editor, MindMap/Flashcard/Quiz editors) are destroyed by the OS as
        // a side effect of this window's own native destruction, which bypasses their managed
        // Closing event entirely - so their unsaved-changes prompts never get a chance to run
        // unless we close them ourselves first, through the normal Close() pipeline, before
        // letting our own close proceed.
        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            if (!WindowCloseCascade.TryCloseOwnedWindows(this))
                e.Cancel = true;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmSettingChange)
            {
                ReducedMotionPreferences.Refresh();
            }

            return IntPtr.Zero;
        }

        private void LocalizationService_CultureChanged(object? sender, EventArgs e)
        {
            Dispatcher.Invoke(ApplyCurrentLanguage);
        }

        private void ApplyCurrentLanguage()
        {
            Language = XmlLanguage.GetLanguage(CultureInfo.CurrentUICulture.IetfLanguageTag);
        }

        private void MainWindow_StateChanged(object? sender, EventArgs e)
        {
            if (WindowState is not (WindowState.Normal or WindowState.Maximized))
                return;

            Dispatcher.BeginInvoke(() =>
            {
                RefreshDashboardVirtualizationHosts();
                EnsureActiveListingDashboardInteractive();
            }, DispatcherPriority.Loaded);
        }

        private void OnDashboardReady(object? sender, EventArgs e)
        {
            if (sender is not MainViewModel vm)
                return;

            if (ResolveDashboardMotionScope(vm.ActiveDashboard) is { } scope)
                EnsureDashboardContentHostRestState(scope);

            if (IsLoaded)
                QueueActiveDashboardEmptyEnterIfNeeded(vm);

            QueueDashboardLayoutRefresh();
            EnsureActiveListingDashboardInteractive();
            Dispatcher.BeginInvoke(EnsureAllListingDashboardsInteractive, DispatcherPriority.ApplicationIdle);
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            DashboardMotionTrace.Attach(this);
            ConfigurePopupAnimations();
            ApplySectionStateImmediately();
            EnsureAllDashboardContentHostsRestState();
            if (DataContext is MainViewModel { IsActiveDashboardReady: true } vm)
                OnDashboardReady(vm, EventArgs.Empty);
            else
                Dispatcher.BeginInvoke(EnsureActiveListingDashboardInteractive, DispatcherPriority.Loaded);
        }

        private void MainWindow_Unloaded(object sender, RoutedEventArgs e)
        {
            CancelDashboardLoading();
            LocalizationService.CultureChanged -= LocalizationService_CultureChanged;
            AttachViewModel(null);
        }

        private void MainWindow_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            AttachViewModel(e.NewValue as MainViewModel);
            if (e.NewValue is MainViewModel vm)
            {
                SetDashboardViewImmediate(vm.ActiveDashboard);
                _lastActiveDashboard = vm.ActiveDashboard;
                if (IsLoaded)
                    QueueActiveDashboardEmptyEnterIfNeeded(vm);
            }

            ApplySectionStateImmediately();
            EnsureAllDashboardContentHostsRestState();
            SyncDashboardLoadingState(e.NewValue as MainViewModel);
            Dispatcher.BeginInvoke(EnsureActiveListingDashboardInteractive, DispatcherPriority.Loaded);
        }

        private void AttachViewModel(MainViewModel? vm)
        {
            if (_observedViewModel != null)
            {
                _observedViewModel.DashboardReady -= OnDashboardReady;
                ReleaseDashboardMotionEngines();
                _observedViewModel.MotionHost = null;
                _observedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
                _observedViewModel.SaveFailed -= LibrarySaveFailed;
                _observedViewModel.Bell.Opening -= OpenOwner;
                _observedViewModel.Bell.PropertyChanged -= Bell_PropertyChanged;
                FollowLibraries(_observedViewModel, false);
            }

            DashboardSelectionDock.Dispose();
            _observedViewModel = vm;
            if (vm is not null) InitializeDashboardSelection(vm);

            if (_observedViewModel != null)
            {
                _observedViewModel.MotionHost = this;
                _observedViewModel.DashboardReady += OnDashboardReady;
                if (_observedViewModel.IsActiveDashboardReady)
                    OnDashboardReady(_observedViewModel, EventArgs.Empty);

                _observedViewModel.PropertyChanged += ViewModel_PropertyChanged;
                _observedViewModel.SaveFailed += LibrarySaveFailed;
                _observedViewModel.Bell.Opening += OpenOwner;
                _observedViewModel.Bell.PropertyChanged += Bell_PropertyChanged;
                FollowLibraries(_observedViewModel, true);
                SyncClearSearchButton(animate: false);
                Dispatcher.BeginInvoke(EnsureAllDashboardContentHostsRestState, DispatcherPriority.Loaded);
                QueueDashboardLayoutRefresh();
            }
        }

        private void AnimateRemovedGroupCard(ItemsControl? itemsControl, Guid groupId)
        {
            if (itemsControl is null)
                return;

            var border = FindGroupCardBorder(itemsControl, groupId);
            if (border is null)
                return;

            CardSurfaceMotionBehavior.PlayExit(border);
        }

        private static FrameworkElement? FindGroupCardBorder(DependencyObject root, Guid groupId)
        {
            if (root is Border { Tag: LibraryGroupViewModel group } && group.GroupId == groupId)
                return (FrameworkElement)root;

            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var found = FindGroupCardBorder(VisualTreeHelper.GetChild(root, i), groupId);
                if (found is not null)
                    return found;
            }

            return null;
        }

        private void ViewModel_DashboardCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Remove)
                return;

            QueueDashboardLayoutRefresh();
        }

        private void QueueDashboardLayoutRefresh()
        {
            if (_dashboardTransitionActive
                || DashboardMotionEngine.ShouldDeferVirtualizationRefresh()
                || _dashboardLayoutRefreshQueued)
                return;

            _dashboardLayoutRefreshQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _dashboardLayoutRefreshQueued = false;
                RefreshDashboardBlockLayouts();
            }), DispatcherPriority.Background);
        }

        private static void InvalidateDashboardBlockLayout(params FrameworkElement?[] elements)
        {
            foreach (var element in elements)
            {
                element?.InvalidateMeasure();
                element?.InvalidateArrange();
            }
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is not MainViewModel vm)
                return;

            Dispatcher.Invoke(() =>
            {
                if (e.PropertyName == nameof(MainViewModel.IsRecentSectionExpanded))
                    AnimateSharedSection(vm, "RecentSectionBody", vm.IsRecentSectionExpanded);
                else if (e.PropertyName == nameof(MainViewModel.IsCalendarSectionExpanded))
                    AnimateSharedSection(vm, "CalendarSectionBody", vm.IsCalendarSectionExpanded);
                else if (e.PropertyName == nameof(MainViewModel.ActiveSearchQuery))
                    SyncClearSearchButton(animate: true);
                else if (e.PropertyName == nameof(MainViewModel.SidebarWidth))
                {
                    AnimateSidebarWidth(vm.SidebarWidth);
                }
                else if (e.PropertyName == nameof(MainViewModel.ActiveDashboard))
                {
                    SyncDashboardLoadingState(vm);
                    AnimateDashboardTransition(vm.ActiveDashboard);
                    CloseNotesDashboardChrome();
                }
                else if (e.PropertyName == nameof(MainViewModel.IsActiveDashboardReady))
                {
                    SyncDashboardLoadingState(vm);
                }
                else if (e.PropertyName == nameof(MainViewModel.IsActiveDashboardLoadFailed))
                {
                    SyncDashboardLoadingState(vm);
                }

                RefreshLoadingLayout(vm);
            });
        }

        /// <summary>While a dashboard loads, its stand-in has the sections the dashboard will have.</summary>
        private void RefreshLoadingLayout(MainViewModel vm)
        {
            if (IsLoadingDashboardActive
                && !vm.IsActiveDashboardReady
                && string.Equals(_loadingDashboard, vm.ActiveDashboard, StringComparison.Ordinal))
                DashboardLoadingShell.SetLayout(BuildDashboardSkeletonLayout(vm));
        }

        private void ApplySectionStateImmediately()
        {
            if (DataContext is not MainViewModel vm)
                return;

            foreach (var recent in PartsOf("RecentSectionBody")) SetSectionVisibilityImmediately(recent, vm.IsRecentSectionExpanded);
            foreach (var calendar in PartsOf("CalendarSectionBody")) SetSectionVisibilityImmediately(calendar, vm.IsCalendarSectionExpanded);
            foreach (var library in vm.Libraries) ShowSectionsImmediately(library);
            SetSidebarWidthImmediately(vm.SidebarWidth);
            DashboardSelectionDock.Refresh();
            EnsureExpandedSectionsNotClipped(vm);

        }

        // The dashboards keep as many cards in a row as they have with the sidebar folded.
        private void MakeRoomForSidebar(double width)
        {
            foreach (var kind in DocumentKinds.All) if (DashboardOf(kind) is Views.Dashboards.DashboardPage page) page.SidebarRoom = MainViewModel.SidebarRoom(width);
        }

        private void SetSidebarWidthImmediately(double width)
        {
            MakeRoomForSidebar(width);
            if (SidebarColumnElement != null)
                SidebarColumnElement.Width = new GridLength(width, GridUnitType.Pixel);
        }

        private void AnimateSidebarWidth(double targetWidth)
        {
            if (SidebarColumnElement is null)
                return;

            var currentWidth = SidebarChromeElement is { } sidebar
                ? SidebarResizeMotion.VisibleWidth(sidebar, SidebarColumnElement.ActualWidth)
                : SidebarColumnElement.ActualWidth;
            if (currentWidth <= 0)
                currentWidth = SidebarColumnElement.Width.Value;

            // Not when a slide has only just begun: it has to be turned around, or it goes on.
            if (!IsSidebarSliding && Math.Abs(currentWidth - targetWidth) < 0.5)
            {
                SidebarColumnElement.Width = new GridLength(targetWidth, GridUnitType.Pixel);
                EndSidebarSlide();
                return;
            }

            if (SidebarChromeElement is not null)
            {
                IsSidebarSliding = true;
                // Its clock first: the time the cards take to be laid out is part of the slide, not a wait before it.
                UiMotion.AnimateSidebarChrome(
                    SidebarChromeElement,
                    SidebarColumnElement,
                    currentWidth,
                    targetWidth,
                    UiMotion.SidebarResizeMs,
                    EndSidebarSlide);
                if (IsSidebarSliding) HoldCardsForSlide(targetWidth); else MakeRoomForSidebar(targetWidth);
                return;
            }

            SidebarColumnElement.Width = new GridLength(targetWidth, GridUnitType.Pixel);
            EndSidebarSlide();
        }

        /// <summary>
        /// The dashboard is laid out beside the sidebar's edge on every frame of its slide; its cards
        /// only once, before it starts, for the width they end at
        /// (<see cref="DashboardVirtualizedCardGrid.HoldWidth"/>). A row keeps its cards; where they would
        /// get too narrow for that, they glide to their new slots like in any reflow. A slide turned
        /// around takes over what the last one held: let go first, all of it would be laid out once
        /// more for a width on the way.
        /// </summary>
        private void HoldCardsForSlide(double sidebarWidth)
        {
            var (grids, cards, recent) = (_sidebarSlideGrids, _sidebarSlideCards, _sidebarSlideRecent);
            (_sidebarSlideGrids, _sidebarSlideCards, _sidebarSlideRecent) = ([], [], null);
            LayOutForSlide(sidebarWidth);
            LetGo(grids.Except(_sidebarSlideGrids), cards, recent == _sidebarSlideRecent ? null : recent);
        }

        private void LayOutForSlide(double sidebarWidth)
        {
            if (DataContext is not MainViewModel { IsActiveDashboardReady: true } vm
                || ResolveDashboardMotionScope(vm.ActiveDashboard) is not { } scope) { MakeRoomForSidebar(sidebarWidth); return; }
            var engine = EnsureDashboardMotionEngine(scope);
            _sidebarSlideGrids = engine.VisibleReflowGrids();
            _sidebarSlideCards = engine.CacheCardsOnScreen();
            // The dashboard narrows by as much as the sidebar widens.
            var delta = SidebarColumnElement!.ActualWidth - sidebarWidth;
            var glides = _sidebarSlideGrids.Any(grid => DashboardMotionEngine.ChangesRows(grid, delta, MainViewModel.SidebarRoom(sidebarWidth)));
            if (glides) PrepareMutation(scope);
            MakeRoomForSidebar(sidebarWidth);
            _sidebarSlideRecent = PartOf(scope.Kind(), "RecentStrip") is ScrollViewer strip ? RecentRow.In(strip) : null;
            // Every width first: the row lays out the window, and the cards with it.
            foreach (var grid in _sidebarSlideGrids) grid.HoldWidth(grid.ActualWidth + delta);
            _sidebarSlideRecent?.Hold(delta);
            UpdateLayout();
            if (glides) CompleteMutation(scope);
        }

        // The grids and cards on screen as a slide starts, held as pictures while it moves them.
        private IReadOnlyList<DashboardVirtualizedCardGrid> _sidebarSlideGrids = [];
        private IReadOnlyList<FrameworkElement> _sidebarSlideCards = [];
        private RecentRow? _sidebarSlideRecent;
        internal bool IsSidebarSliding { get; private set; }

        private static void LetGo(IEnumerable<DashboardVirtualizedCardGrid> grids, IReadOnlyList<FrameworkElement> cards, RecentRow? recent)
        {
            DashboardMotionEngine.ReleaseCards(cards);
            foreach (var grid in grids) grid.HoldWidth(null);
            recent?.Hold(null);
        }

        private void EndSidebarSlide()
        {
            LetGo(_sidebarSlideGrids, _sidebarSlideCards, _sidebarSlideRecent);
            (_sidebarSlideGrids, _sidebarSlideCards, _sidebarSlideRecent) = ([], [], null);
            IsSidebarSliding = false;
            // Where the calendar stands is decided once the page has its width, not on the way there.
            foreach (var kind in DocumentKinds.All) (DashboardOf(kind) as Views.Dashboards.DashboardPage)?.PlaceCalendar();
        }

        private static void EnsureExpandedSectionsNotClipped(MainViewModel vm)
        {
            if (Application.Current?.MainWindow is not MainWindow window)
                return;

            void Allow(bool expanded, IEnumerable<FrameworkElement?> sections)
            {
                if (!expanded) return;
                foreach (var section in sections) if (section is not null) AllowExpandedSectionContent(section);
            }
            Allow(vm.IsRecentSectionExpanded, window.PartsOf("RecentSectionBody"));
            Allow(vm.IsCalendarSectionExpanded, window.PartsOf("CalendarSectionBody"));
            foreach (var library in vm.Libraries) window.AllowExpandedSections(library);
        }

        private static void AllowExpandedSectionContent(FrameworkElement section)
        {
            section.ClipToBounds = false;
        }

        private static void SetSectionVisibilityImmediately(FrameworkElement? section, bool isExpanded)
        {
            if (section is null)
                return;

            UiMotion.AnimateLayoutReveal(section, isExpanded, animate: false);
        }

        private void AnimateSectionVisibility(FrameworkElement? section, bool isExpanded, Action? onComplete = null)
        {
            if (section is null)
            {
                onComplete?.Invoke();
                return;
            }

            UiMotion.AnimateLayoutReveal(section, isExpanded, onComplete);
        }

        /// <summary>Recents and the calendar fold together on every dashboard: the one in front is seen doing it.</summary>
        private void AnimateSharedSection(MainViewModel vm, string part, bool isExpanded)
        {
            var active = PartOf(vm.ActiveKind, part);
            foreach (var section in PartsOf(part))
                if (!ReferenceEquals(section, active)) SetSectionVisibilityImmediately(section, isExpanded);

            AnimateSectionVisibility(active, isExpanded, ScheduleAllDashboardVirtualizationRefreshAfterSectionAnimation);
        }

        private void ScheduleAllDashboardVirtualizationRefreshAfterSectionAnimation()
            => ScheduleVirtualizationRefreshAfterSectionAnimation(() => RefreshDashboardVirtualizationHosts());

        private void ScheduleVirtualizationRefreshAfterSectionAnimation(Action refresh)
            => ScheduleMotionRefreshAfterAnimation(refresh, UiMotion.SectionMs);

        private void ScheduleReflowVirtualizationRefresh(DashboardMotionScope scope)
            => ScheduleMotionRefreshAfterAnimation(() => RefreshDashboardVirtualizationHosts(scope), UiMotion.ReflowMs);

        private static void ScheduleMotionRefreshAfterAnimation(Action refresh, int durationMs)
        {
            var timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(durationMs + 16)
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                refresh();
            };
            timer.Start();
        }

        private void AnimateDashboardSectionPairSwap(
            FrameworkElement? firstSection,
            FrameworkElement? secondSection,
            Action applySwap,
            DashboardMotionScope motionScope,
            Action? afterSwap = null)
        {
            if (ShouldApplyReorderMotionInstantly())
            {
                applySwap();
                afterSwap?.Invoke();
                return;
            }

            if (firstSection is null || secondSection is null)
            {
                applySwap();
                afterSwap?.Invoke();
                return;
            }

            if (firstSection.Visibility != Visibility.Visible || secondSection.Visibility != Visibility.Visible)
            {
                applySwap();
                afterSwap?.Invoke();
                return;
            }

            var parent = VisualTreeHelper.GetParent(firstSection) as UIElement;
            if (parent is null || !ReferenceEquals(VisualTreeHelper.GetParent(secondSection), parent))
            {
                applySwap();
                afterSwap?.Invoke();
                return;
            }

            var engine = EnsureDashboardMotionEngine(motionScope);
            engine.BeginLayoutAnimation();

            parent.UpdateLayout();
            var firstOldY = MeasureTopOffset(firstSection, parent);
            var secondOldY = MeasureTopOffset(secondSection, parent);

            applySwap();

            Dispatcher.BeginInvoke(() =>
            {
                RunFlipPairAnimation(
                    firstSection,
                    secondSection,
                    parent,
                    firstOldY,
                    secondOldY,
                    engine,
                    afterSwap);
            }, DispatcherPriority.Render);
        }

        private bool ShouldApplyReorderMotionInstantly()
            => _dashboardTransitionActive || UiMotion.IsMotionDisabled;

        private static double MeasureTopOffset(FrameworkElement element, UIElement relativeTo)
        {
            try
            {
                return element.TransformToAncestor(relativeTo).Transform(new Point(0, 0)).Y;
            }
            catch (InvalidOperationException)
            {
                return 0;
            }
        }

        private void RunFlipPairAnimation(
            FrameworkElement first,
            FrameworkElement second,
            UIElement parent,
            double firstOldY,
            double secondOldY,
            DashboardMotionEngine engine,
            Action? onAllComplete = null)
        {
            parent.UpdateLayout();
            var firstDelta = firstOldY - MeasureTopOffset(first, parent);
            var secondDelta = secondOldY - MeasureTopOffset(second, parent);

            var animations = 0;
            if (Math.Abs(firstDelta) >= 0.5)
                animations++;
            if (Math.Abs(secondDelta) >= 0.5)
                animations++;

            if (animations == 0)
            {
                engine.EndLayoutAnimation();
                onAllComplete?.Invoke();
                return;
            }

            var remaining = animations;
            void OnOneComplete()
            {
                remaining--;
                if (remaining > 0)
                    return;

                engine.EndLayoutAnimation();
                onAllComplete?.Invoke();
            }

            AnimateSectionFlipOffset(first, firstDelta, OnOneComplete);
            AnimateSectionFlipOffset(second, secondDelta, OnOneComplete);
        }

        private static void AnimateSectionFlipOffset(FrameworkElement element, double startOffset, Action? onComplete = null)
        {
            if (Math.Abs(startOffset) < 0.5)
            {
                onComplete?.Invoke();
                return;
            }

            element.RenderTransformOrigin = new Point(0.5, 0);
            var translate = UiMotion.EnsureTranslate(element);
            UiMotion.Stop(element);
            UiMotion.Clear(element, UIElement.OpacityProperty);
            translate.Y = startOffset;

            UiMotion.RunComposited(
                element,
                new[]
                {
                    UiMotion.Track(UiMotion.ReflowMs, UiMotion.InOutCubic, startOffset, 0, value => translate.Y = value)
                },
                () =>
                {
                    translate.Y = 0;
                    onComplete?.Invoke();
                });
        }

        private ScrollViewer? ResolveActiveDashboardScrollViewer()
        {
            if (DataContext is not MainViewModel vm)
                return null;

            return PartOf(vm.ActiveKind, "DashboardScrollViewer") as ScrollViewer;
        }

        private void ConfigurePopupAnimations()
        {
            UiMotion.ConfigurePopupsForWindow(this);
        }

        private void AnimateDashboardTransition(string newDashboard)
        {
            if (!IsLoaded || string.IsNullOrWhiteSpace(newDashboard))
                return;

            if (IsLoadingDashboardActive)
            {
                EnterDashboardLoading(newDashboard);
                return;
            }

            if (string.IsNullOrEmpty(_lastActiveDashboard)
                || string.Equals(_lastActiveDashboard, newDashboard, StringComparison.Ordinal))
            {
                SetDashboardViewImmediate(newDashboard);
                _lastActiveDashboard = newDashboard;
                Dispatcher.BeginInvoke(EnsureAllListingDashboardsInteractive, DispatcherPriority.Loaded);
                return;
            }

            var previousDashboard = _lastActiveDashboard;
            var outgoing = ResolveDashboardView(previousDashboard);
            var incoming = ResolveDashboardView(newDashboard);
            if (outgoing is null || incoming is null)
            {
                _dashboardTransitionActive = false;
                SetDashboardViewImmediate(newDashboard);
                _lastActiveDashboard = newDashboard;
                return;
            }

            if (ResolveDashboardMotionScope(previousDashboard) is { } previousScope)
            {
                EnsureDashboardContentHostRestState(previousScope);
                EnsureRecentSectionRestState(previousScope);
            }

            _lastActiveDashboard = newDashboard;
            _dashboardTransitionActive = true;
            UiMotion.SuppressChildEntrances = true;

            incoming.Visibility = Visibility.Visible;
            incoming.Opacity = 0;
            incoming.IsHitTestVisible = true;
            outgoing.IsHitTestVisible = false;

            Dispatcher.BeginInvoke(() =>
            {
                if (_lastActiveDashboard != newDashboard) return;
                incoming.UpdateLayout();
                outgoing.UpdateLayout();

                if (ResolveDashboardMotionScope(newDashboard) is { } preparedScope)
                {
                    EnsureDashboardContentHostRestState(preparedScope);
                    EnsureRecentSectionRestState(preparedScope);
                }

                if (ResolveDashboardMotionScope(newDashboard) is { } choreographyScope)
                    PlayDashboardNavigationChoreography(choreographyScope, incoming);

                UiMotion.CrossFadeDashboardPanelsComposited(
                    outgoing,
                    incoming,
                    () =>
                    {
                        if (!string.Equals(_lastActiveDashboard, newDashboard, StringComparison.Ordinal)
                            || !string.Equals(_observedViewModel?.ActiveDashboard, newDashboard, StringComparison.Ordinal))
                        {
                            SetDashboardViewImmediate(_lastActiveDashboard);
                            outgoing.IsHitTestVisible = true;
                            incoming.IsHitTestVisible = true;
                            return;
                        }

                        incoming.IsHitTestVisible = true;
                        outgoing.IsHitTestVisible = true;
                        // One a quick second switch passed over has faded out, but nothing put it away.
                        ShowOnly(newDashboard);
                        _dashboardTransitionActive = false;
                        UiMotion.SuppressChildEntrances = false;

                        QueueDashboardLayoutRefresh();

                        Dispatcher.BeginInvoke(EnsureActiveListingDashboardInteractive, DispatcherPriority.Loaded);
                    });
            }, DispatcherPriority.Render);
        }

        private void SetDashboardViewImmediate(string dashboard)
        {
            UiMotion.SuppressChildEntrances = false;
            ReleaseArrivingSections();
            ShowOnly(dashboard);
        }

        private void ShowOnly(string dashboard)
        {
            foreach (var view in AllDashboardViews())
            {
                if (view is null)
                    continue;

                var isActive = ReferenceEquals(view, ResolveDashboardView(dashboard));
                view.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
                view.Opacity = 1;
            }
        }

        private FrameworkElement? ResolveDashboardView(string? dashboard)
            => DocumentKinds.All.Where(kind => kind.Dashboard() == dashboard).Select(DashboardOf).FirstOrDefault();

        private IEnumerable<FrameworkElement?> AllDashboardViews() => DocumentKinds.All.Select(DashboardOf);

        private void QueueActiveDashboardEmptyEnterIfNeeded(MainViewModel vm)
        {
            QueueEmptyDashboardEnterAnimation(vm.ActiveLibrary is { ShowsEmpty: true, Kind: var kind } ? PartOf(kind, "EmptyDashboardPanel") : null);
        }

        private void AttachDashboardPresenceHandlers()
        {
            if (_dashboardPresenceHandlersAttached)
                return;

            _dashboardPresenceHandlersAttached = true;

            foreach (var kind in DocumentKinds.All)
                AttachEmptyDashboardPresenceHandler(PartOf(kind, "EmptyDashboardPanel"), kind.Dashboard(), () => IsEmpty(_observedViewModel, kind));
        }

        private void AttachEmptyDashboardPresenceHandler(
            FrameworkElement? panel,
            string dashboard,
            Func<bool> isStillEmpty)
        {
            if (panel is null)
                return;

            panel.IsVisibleChanged += (_, _) =>
            {
                if (panel.Visibility != Visibility.Visible || !IsLoaded)
                    return;

                ScheduleEmptyDashboardEnter(panel, dashboard, isStillEmpty);
            };
        }

        private void ScheduleEmptyDashboardEnter(
            FrameworkElement? panel,
            string dashboard,
            Func<bool>? isStillEmpty = null)
        {
            // A switch of dashboards brings the empty page in itself.
            if (panel is null || !IsLoaded || _dashboardTransitionActive)
                return;

            if (!_emptyDashboardEnterScheduled.Add(panel))
                return;

            Dispatcher.BeginInvoke(() =>
            {
                _emptyDashboardEnterScheduled.Remove(panel);

                if (panel.Visibility != Visibility.Visible)
                    return;

                if (DataContext is not MainViewModel vm)
                    return;

                if (!string.Equals(vm.ActiveDashboard, dashboard, StringComparison.Ordinal))
                    return;

                if (isStillEmpty is not null && !isStillEmpty())
                    return;

                if (ResolveDashboardView(dashboard) is { Opacity: < 0.98 })
                    return;

                UiMotion.Stop(panel);
                if (IsLoadingDashboardActive || UiMotion.ShouldSkipDashboardRevealMotion())
                {
                    panel.Opacity = 1;
                    if (panel is Panel container)
                    {
                        foreach (var child in container.Children.OfType<FrameworkElement>())
                            UiMotion.EnsureContentRevealRestState(child);
                    }

                    return;
                }

                UiMotion.AnimateEmptyDashboardEnter(panel);
            }, DispatcherPriority.Render);
        }

        private void QueueEmptyDashboardEnterAnimation(FrameworkElement? panel)
        {
            if (panel is null)
                return;

            foreach (var kind in DocumentKinds.All)
                if (ReferenceEquals(panel, PartOf(kind, "EmptyDashboardPanel")))
                    ScheduleEmptyDashboardEnter(panel, kind.Dashboard(), () => IsEmpty(_observedViewModel, kind));
        }

        private void SidebarSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            SettingsMenuButton_Click(sender, e);
            if (Updates?.HasAvailableUpdate == true) SettingsPanelControl.ShowUpdatesSection();
        }

        private void CloseNotesDashboardChrome()
        {
            foreach (var page in AllDashboardViews())
                (page?.FindName("CreationMenu") as DashboardCreateMenu)?.CloseImmediately();
            CollapseTopSearchPanel();
        }

        private void SortNotesButton_Click(object sender, RoutedEventArgs e)
        {
            CollapseTopSearchPanel();
            var menu = new MoreMenu();
            foreach (var option in ((MainViewModel)DataContext).ActiveSortOptions) menu.Choice(option.DisplayName, option.IsSelected, () => option.IsSelected = true);
            menu.Open((Button)sender);
        }

        private void TagsFilterButton_Click(object sender, RoutedEventArgs e)
        {
            CollapseTopSearchPanel();
            var model = (MainViewModel)DataContext;
            MoreMenu.OpenTags((Button)sender, [.. model.ActiveTagFilters], "NoTagsFound", () => model.ClearTagFiltersCommand.Execute(null));
        }

        private void DashboardSectionsButton_Click(object sender, RoutedEventArgs e)
        {
            CollapseTopSearchPanel();
            var model = (MainViewModel)DataContext;
            new MoreMenu()
                .Switch(AppIconKind.History, "RecentSection", model.IsRecentSectionVisible, on => model.IsRecentSectionVisible = on)
                .Switch(AppIconKind.Schedule, "CalendarSection", model.IsCalendarSectionVisible, on => model.IsCalendarSectionVisible = on)
                .Switch(AppIconKind.Group, "Groups", model.ShowsGroupsHere, on => model.ShowsGroupsHere = on)
                .Switch(AppIconKind.Sections, "UngroupedItems", model.ShowsUngroupedHere, on => model.ShowsUngroupedHere = on)
                .Open((Button)sender);
        }

        private void TopSearchButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isTopSearchPanelOpen)
            {
                CollapseTopSearchPanel();
                return;
            }

            ExpandTopSearchPanel();
        }

        private void TopSearchTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape)
                return;

            CollapseTopSearchPanel();
            e.Handled = true;
        }

        private void AboutButton_Click(object sender, RoutedEventArgs e)
        {
            var aboutPanel = this.FindName("AboutPanelControl") as AboutPanel;
            if (aboutPanel != null)
            {
                aboutPanel.DataContext = this.DataContext;
                aboutPanel.ShowAnimated();
            }
        }

        private void SidebarTrashButton_Click(object sender, RoutedEventArgs e)
        {
            var trashPanel = this.FindName("TrashPanelControl") as TrashPanel;
            if (trashPanel != null)
            {
                trashPanel.DataContext = this.DataContext;
                trashPanel.ShowAnimated();
            }
        }

        private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
        {
            if (this.DataContext is ViewModels.MainViewModel vm)
                vm.ActiveSearchQuery = string.Empty;

            e.Handled = true;
            Dispatcher.BeginInvoke(() =>
            {
                TopSearchTextBox.Focus();
                TopSearchTextBox.CaretIndex = TopSearchTextBox.Text.Length;
            }, DispatcherPriority.Input);
        }

        private void SyncClearSearchButton(bool animate)
        {
            var show = !string.IsNullOrEmpty(_observedViewModel?.ActiveSearchQuery);
            if (show == _clearSearchButtonShown) return;
            _clearSearchButtonShown = show;
            var button = ClearSearchButton;
            button.Visibility = Visibility.Visible;
            button.Width = ClearSearchButtonWidth;
            button.Margin = new Thickness(ClearSearchButtonMargin, 0, 0, 0);
            button.IsHitTestVisible = show;
            UiMotion.EnsureScale(button, 1).ScaleX = 1;
            UiMotion.EnsureScale(button, 1).ScaleY = 1;
            if (animate) UiMotion.Fade(button, show ? 1 : 0, 120);
            else ApplyClearSearchButtonRestState(button, show);
        }

        private static void ApplyClearSearchButtonRestState(Button button, bool show)
        {
            SurfaceMotion.Stop(button);
            button.Visibility = Visibility.Visible;
            button.IsHitTestVisible = show;
            button.Opacity = show ? 1 : 0;
            button.Width = ClearSearchButtonWidth;
            button.Margin = new Thickness(ClearSearchButtonMargin, 0, 0, 0);
            var scale = UiMotion.EnsureScale(button, 1);
            scale.ScaleX = scale.ScaleY = 1;
        }

        private void ExpandTopSearchPanel()
        {
            _isTopSearchPanelOpen = true;
            TopSearchPanel.Width = TopSearchExpandedWidth;
            UiMotion.AnimateLayoutReveal(TopSearchPanel, true, axis: Orientation.Horizontal, soften: true);
            Dispatcher.BeginInvoke(() =>
            {
                if (!_isTopSearchPanelOpen) return;
                TopSearchTextBox.Focus();
                TopSearchTextBox.SelectAll();
            }, DispatcherPriority.Input);
        }

        private void CollapseTopSearchPanel()
        {
            if (!_isTopSearchPanelOpen)
                return;
            _isTopSearchPanelOpen = false;
            if (TopSearchTextBox.IsKeyboardFocusWithin) TopSearchButton.Focus();
            UiMotion.AnimateLayoutReveal(TopSearchPanel, false, axis: Orientation.Horizontal, soften: true);
        }

        // Open editor for a specific note card
        public void OpenNoteEditor(NoteCardViewModel noteViewModel)
        {
            EditorWorkspace.OpenNote(noteViewModel);
        }

        internal void OpenFlashcardCombineMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not MainViewModel vm)
                return;

            var window = new Scriblucent.Views.FlashcardCombineWindow(vm)
            {
                Owner = this
            };
            window.ShowDialog();
        }

        internal void ImportDashboardItems(EditorDocumentKind kind)
        {
            if (kind == EditorDocumentKind.Note)
            {
                CloseNotesDashboardChrome();
                if (DataContext is MainViewModel vm) new Views.NoteImportDialog(vm) { Owner = this }.ShowDialog();
                return;
            }
            var words = kind.Words().Import;
            var files = new Microsoft.Win32.OpenFileDialog
            {
                Multiselect = true,
                Filter = LocalizationService.GetString(words + "DialogFilter"),
                Title = LocalizationService.GetString(words + "DialogTitle")
            };
            if (files.ShowDialog() != true) return;
            Action<string[], bool> import = kind switch
            {
                EditorDocumentKind.Flashcards => ImportFlashcardsFiles,
                EditorDocumentKind.MindMap => ImportMindMapFiles,
                _ => ImportQuizFiles
            };
            import(files.FileNames, false);
        }

        private void ImportFlashcardsFiles(string[] fileNames, bool openEditor = false)
        {
            if (DataContext is not MainViewModel vm)
                return;

            // Ask once for the whole batch, and only if at least one selected file could actually
            // carry progress data - CSV/TXT can never represent it, so they never trigger this.
            var keepProgress = false;
            var progressCapableFiles = fileNames
                .Where(FlashcardFileService.IsScribFlashPath)
                .ToList();

            if (progressCapableFiles.Count > 0)
            {
                var anyHasProgress = progressCapableFiles.Any(path =>
                {
                    try
                    {
                        return FlashcardFileService.HasProgressData(FlashcardFileService.LoadScribFlashDocument(path));
                    }
                    catch
                    {
                        return false;
                    }
                });

                if (anyHasProgress)
                {
                    var choice = ModernDialog.Show(
                        this,
                        LocalizationService.GetString("FlashcardImportKeepProgressTitle"),
                        LocalizationService.GetString("FlashcardImportKeepProgressPrompt"),
                        ModernDialogTone.Question,
                        LocalizationService.GetString("FlashcardImportKeepProgressDiscard"),
                        LocalizationService.GetString("Cancel"),
                        LocalizationService.GetString("FlashcardImportKeepProgressKeep"));

                    switch (choice)
                    {
                        case ModernDialogResult.Primary:
                            keepProgress = false;
                            break;
                        case ModernDialogResult.Secondary:
                            keepProgress = true;
                            break;
                        default:
                            return;
                    }
                }
            }

            var imported = new List<FlashcardSetDocument>();
            var warnings = new List<string>();
            foreach (var filePath in fileNames)
            {
                try
                {
                    var document = FlashcardFileService.LoadAnyFlashcardDocument(
                        filePath,
                        Path.GetFileNameWithoutExtension(filePath),
                        keepProgress,
                        out var fileWarnings);
                    imported.Add(document);
                    warnings.AddRange(fileWarnings.Select(warning => $"{Path.GetFileName(filePath)}: {warning}"));
                }
                catch (Exception ex)
                {
                    ModernDialog.ShowError(this, LocalizationService.GetString("Error"),
                        $"{LocalizationService.GetString("ImportError")}\n{Path.GetFileName(filePath)}\n\n{ex.Message}");
                }
            }

            if (imported.Count == 0)
                return;

            // All at once: a multi-file import pays one save, not one per file.
            vm.FlashcardSets.AddImported(imported);

            if (openEditor)
            {
                foreach (var document in imported) EditorWorkspace.OpenFlashcards(document);
                if (warnings.Count == 0) return;
            }

            var summary = LocalizationService.Count("FlashcardImportSuccessCount", imported.Count);
            if (warnings.Count > 0)
                summary += "\n\n" + string.Join("\n", warnings);

            ModernDialog.ShowInfo(this, LocalizationService.GetString("FlashcardImport"), summary);
        }

        /// <param name="group">The group whose heading asked for it, where the new one goes.</param>
        internal void CreateDashboardItem(EditorDocumentKind kind, object? group = null)
        {
            if (DataContext is not MainViewModel { CanCreateDashboardItem: true }) return;
            CloseNotesDashboardChrome();
            ExpandDroppedGroup(group);
            EditorWorkspace.Create(kind, (group as LibraryGroupViewModel)?.GroupId);
        }

        private void OpenQuizLibraryButton_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not MainViewModel vm)
                return;

            var window = new QuizLibraryWindow(vm)
            {
                Owner = this
            };

            window.ShowDialog();
        }

        internal void OpenNoteById(MainViewModel vm, Guid noteId)
        {
            var note = vm.Notes.Find(noteId);
            if (note is null)
                return;

            OpenNoteEditor(note);
        }

        // Settings menu button click handler
        private void SettingsMenuButton_Click(object sender, RoutedEventArgs e)
        {
            var settingsPanel = this.FindName("SettingsPanelControl") as SettingsPanel;
            if (settingsPanel != null)
            {
                settingsPanel.DataContext = this.DataContext;
                settingsPanel.ShowAnimated();
            }
        }
        /// <summary>A document's schedule, in the panel of the window it was asked from.</summary>
        internal static void ShowItemSchedule(NoteSchedulePanel? panel, MainViewModel vm, ILibraryItem item)
            => panel?.ShowAnimated(vm, item.Document.Schedules ?? [], entries => vm.LibraryOf(item.Kind).SetSchedules(item, entries), LocalizationService.GetString("CalendarScheduleHeading"),
                $"{LocalizationService.GetString(item.Kind.NameKey())} · {item.Document.Title}");

        private void DeleteSelectedMassButton_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not MainViewModel vm || !vm.IsMassSelectMode || vm.ActiveMassSelectedCount <= 0)
                return;

            if (vm.DeleteSelectedNotesCommand.CanExecute(null))
                vm.DeleteSelectedNotesCommand.Execute(null);
        }

        internal void DashboardListing_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dashboardListingPress = ResolveDashboardListingFromElement(sender as FrameworkElement) is { } listing ? (listing, e.GetPosition(null)) : null;
        }

        internal void DashboardListing_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            // Let go somewhere else, or carried (the list drags it), the press is over.
            if (e.LeftButton != MouseButtonState.Pressed || DashboardDragGhost.IsCarried(_dashboardListingPress?.InWindow, e))
                _dashboardListingPress = null;
        }

        internal void DashboardListing_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            var listing = ResolveDashboardListingFromElement(sender as FrameworkElement);
            var pressedHere = listing is not null && ReferenceEquals(_dashboardListingPress?.Listing, listing);
            _dashboardListingPress = null;
            if (!pressedHere)
            {
                e.Handled = true;
                return;
            }

            if (IsWithinCardActions(e.OriginalSource as DependencyObject))
                return;

            if (CollectionSelectionToggle.IsSelectionToggle(e.OriginalSource as DependencyObject))
                return;

            if (DataContext is MainViewModel { IsMassSelectMode: true } massSelectVm)
            {
                // The shared frame owns body selection and modifier ranges.
                e.Handled = true;
                return;
            }

            OpenDashboardItem(listing, OpensBehind);
            e.Handled = true;
        }

        internal void DashboardGroupBorder_PreviewDragOver(object sender, DragEventArgs e)
            => ShowDropTarget(ResolveGroupDropZoneBorder(sender as DependencyObject), CanDropOnGroup((sender as FrameworkElement)?.Tag, e), e);

        internal void DashboardGroupBorder_PreviewDragLeave(object sender, DragEventArgs e)
        {
            LeaveDropTarget(ResolveGroupDropZoneBorder(sender as DependencyObject));
            e.Handled = true;
        }

        internal void DashboardGroupBorder_PreviewDrop(object sender, DragEventArgs e)
        {
            try
            {
                if (DataContext is not MainViewModel vm || sender is not FrameworkElement { Tag: { } target } || !CanDropOnGroup(target, e))
                    return;

                if (target is LibraryGroupViewModel group && vm.LibraryOf(group.Kind).MoveToGroup(ItemReorderBehavior.Cards(e.Data), group.GroupId))
                {
                    ExpandDroppedGroup(group);
                    QueueDashboardLayoutRefresh();
                }
                e.Handled = true;
            }
            finally
            {
                LeaveDropTarget(ResolveGroupDropZoneBorder(sender as DependencyObject));
            }
        }

        internal void DashboardUngroupedDropZone_DragOver(object sender, DragEventArgs e)
            => ShowDropTarget(ResolveUngroupedDropZoneBorder(sender as DependencyObject), CanDropToUngrouped(e), e);

        private static void LeaveDropTarget(Border? border) { if (border is not null) DropArea.Leave(border); }

        private static void ShowDropTarget(Border? border, bool canDrop, DragEventArgs e)
        {
            if (canDrop) DropArea.Show(border); else LeaveDropTarget(border);
            e.Effects = canDrop ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        }

        internal void DashboardUngroupedDropZone_DragLeave(object sender, DragEventArgs e)
        {
            LeaveDropTarget(ResolveUngroupedDropZoneBorder(sender as DependencyObject));
            e.Handled = true;
        }

        internal void DashboardUngroupedDropZone_Drop(object sender, DragEventArgs e)
        {
            try
            {
                if (DataContext is not MainViewModel vm || !CanDropToUngrouped(e)) return;
                var cards = ItemReorderBehavior.Cards(e.Data);
                vm.LibraryOf(cards[0].Kind).MoveToGroup(cards, null);
                QueueDashboardLayoutRefresh();
                e.Handled = true;
            }
            finally
            {
                LeaveDropTarget(ResolveUngroupedDropZoneBorder(sender as DependencyObject));
            }
        }

        private static bool CanDropToUngrouped(DragEventArgs e) => ItemReorderBehavior.Cards(e.Data).Any(card => card.Document.GroupId is not null);

        private static bool CanDropOnGroup(object? target, DragEventArgs e)
            => target is LibraryGroupViewModel group && ItemReorderBehavior.Cards(e.Data).Any(card => card.Kind == group.Kind && card.Document.GroupId != group.GroupId);

        private static object? ResolveDashboardListingFromElement(FrameworkElement? element) => element?.Tag as ILibraryItem ?? element?.DataContext as ILibraryItem;

        internal static void ExpandDroppedGroup(object? group)
        {
            if (group is LibraryGroupViewModel dropped) dropped.Disclosure.IsExpanded = true;
        }

        private static bool IsUngroupedDropZoneBorder(Border border)
            => border.Name == "UngroupedSectionContainer";

        private static Border? ResolveGroupDropZoneBorder(DependencyObject? source)
        {
            while (source != null)
            {
                if (source is Border border
                    && border.Tag is LibraryGroupViewModel)
                    return border;

                source = VisualTreeHelper.GetParent(source);
            }

            return null;
        }

        private static Border? ResolveUngroupedDropZoneBorder(DependencyObject? source)
        {
            while (source != null)
            {
                if (source is Border border && IsUngroupedDropZoneBorder(border))
                    return border;

                source = VisualTreeHelper.GetParent(source);
            }

            return null;
        }

        private static bool IsWithinCardActions(DependencyObject? source)
        {
            while (source is not null and not CardActions) source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
            return source is not null;
        }

        private void ImportMindMapFiles(string[] fileNames, bool openEditor = false)
        {
            if (DataContext is not MainViewModel vm)
                return;

            var imported = new List<MindMapDocument>();
            foreach (var filePath in fileNames)
            {
                try
                {
                    var document = MindMapFileService.LoadAnyDocument(filePath, Path.GetFileNameWithoutExtension(filePath));
                    imported.Add(document);
                }
                catch (Exception ex)
                {
                    ModernDialog.ShowError(this, LocalizationService.GetString("Error"),
                        $"{LocalizationService.GetString("ImportError")}\n{Path.GetFileName(filePath)}\n\n{ex.Message}");
                }
            }

            if (imported.Count == 0)
                return;

            // All at once: a multi-file import pays one save, not one per file.
            vm.MindMaps.AddImported(imported);

            if (openEditor)
            {
                foreach (var document in imported) EditorWorkspace.OpenMindMap(document);
                return;
            }

            ModernDialog.ShowInfo(this, LocalizationService.GetString("MindMapImport"),
                LocalizationService.Count("MindMapImportSuccessCount", imported.Count));
        }

        private void ImportQuizFiles(string[] fileNames, bool openEditor = false)
        {
            if (DataContext is not MainViewModel vm)
                return;

            // Ask once for the whole batch, and only if at least one selected file could actually
            // carry progress data - GIFT/CSV can never represent it, so they never trigger this.
            var keepProgress = false;
            var progressCapableFiles = fileNames
                .Where(path => QuizFileService.IsScribQuizPath(path) || QuizFileService.IsLegacyJsonPath(path))
                .ToList();

            if (progressCapableFiles.Count > 0)
            {
                var anyHasProgress = progressCapableFiles.Any(path =>
                {
                    try
                    {
                        return QuizFileService.HasProgressData(QuizFileService.LoadScribQuizDocument(path));
                    }
                    catch
                    {
                        return false;
                    }
                });

                if (anyHasProgress)
                {
                    var choice = ModernDialog.Show(
                        this,
                        LocalizationService.GetString("QuizImportKeepProgressTitle"),
                        LocalizationService.GetString("QuizImportKeepProgressPrompt"),
                        ModernDialogTone.Question,
                        LocalizationService.GetString("QuizImportKeepProgressDiscard"),
                        LocalizationService.GetString("Cancel"),
                        LocalizationService.GetString("QuizImportKeepProgressKeep"));

                    switch (choice)
                    {
                        case ModernDialogResult.Primary:
                            keepProgress = false;
                            break;
                        case ModernDialogResult.Secondary:
                            keepProgress = true;
                            break;
                        default:
                            return;
                    }
                }
            }

            var imported = new List<QuizDocument>();
            var warnings = new List<string>();
            foreach (var filePath in fileNames)
            {
                try
                {
                    var document = QuizFileService.LoadAnyQuizDocument(
                        filePath,
                        Path.GetFileNameWithoutExtension(filePath),
                        keepProgress,
                        out var fileWarnings);
                    imported.Add(document);
                    warnings.AddRange(fileWarnings.Select(warning => $"{Path.GetFileName(filePath)}: {warning}"));
                }
                catch (Exception ex)
                {
                    ModernDialog.ShowError(this, LocalizationService.GetString("Error"),
                        $"{LocalizationService.GetString("ImportError")}\n{Path.GetFileName(filePath)}\n\n{ex.Message}");
                }
            }

            if (imported.Count == 0)
                return;

            // All at once: a multi-file import pays one save, not one per file.
            vm.Quizzes.AddImported(imported);

            if (openEditor)
            {
                foreach (var document in imported) EditorWorkspace.OpenQuiz(document);
                if (warnings.Count == 0) return;
            }

            var summary = LocalizationService.Count("QuizImportSuccessCount", imported.Count);
            if (warnings.Count > 0)
                summary += "\n\n" + string.Join("\n", warnings);

            ModernDialog.ShowInfo(this, LocalizationService.GetString("QuizImport"), summary);
        }

    }
}
