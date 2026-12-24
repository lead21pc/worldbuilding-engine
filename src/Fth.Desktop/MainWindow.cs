using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AvaloniaEdit;
using Fth.Core;

namespace Fth.Desktop;

internal sealed class MainWindow : Window
{
    private static readonly IBrush accent = new SolidColorBrush(Color.FromArgb(40, 90, 140, 220));
    private static readonly IBrush border = new SolidColorBrush(Color.FromArgb(110, 128, 128, 128));
    private static readonly IBrush warning = new SolidColorBrush(Color.FromArgb(60, 230, 160, 30));

    private readonly AppSettings settings;
    private readonly Func<string, IModelSession>? openSession;

    // Drafts are kept per task; the empty key belongs to the new conversation.
    private readonly Dictionary<string, string> drafts = [];
    private readonly Dictionary<string, Control> visibleCards = [];

    private readonly Grid mainView = new() { ColumnDefinitions = new("240,*"), RowDefinitions = new("Auto,*") };
    private readonly Border setupView = new() { Name = "SetupView", Padding = new(32) };
    private readonly TextBlock folderText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock setupError = CreateErrorText();
    private readonly Button consentButton = new() { Name = "ConsentButton" };
    private readonly Border readOnlyBanner = new() { Name = "ReadOnlyBanner", Background = warning, Padding = new(12, 8), IsVisible = false };
    private readonly TextBlock readOnlyText = CreateText("");
    private readonly ListBox taskList = new() { Name = "TaskList" };
    private readonly TextBlock privateControlsText = new() { Name = "PrivateControls", FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Button changeFolderButton = CreateButton("ChangeFolderButton", UserText.ChangeFolder);
    private readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly StackPanel transcript = new() { Name = "Transcript", Spacing = 12 };
    private readonly StackPanel cards = new() { Name = "Cards", Spacing = 12 };
    private readonly TextBlock statusText = new() { Name = "StatusText", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock errorText = CreateErrorText();
    private readonly TextEditor composer = CreateEditor("Composer", UserText.ComposerLabel, 72, 200);
    private readonly Button sendButton = CreateButton("SendButton", UserText.Send);
    private readonly Button stopButton = CreateButton("StopButton", UserText.Stop);
    private readonly Button continueButton = CreateButton("ContinueButton", UserText.Continue);
    private readonly CheckBox historyCheckBox = new() { Name = "HistoryCheckBox", Content = UserText.AllowHistory };
    private readonly ComboBox modelChoice = new() { Name = "ModelChoice" };
    private readonly ComboBox operationChoice = new() { Name = "OperationChoice" };

    private string? chosenFolder;
    private string? selectedId;
    private string transcriptKey = "";
    private bool refreshingList;
    private bool closing;

    internal Workspace? Workspace { get; private set; }

    internal MainWindow(AppSettings settings, Func<string, IModelSession>? openSession = null)
    {
        this.settings = settings;
        this.openSession = openSession;
        Title = UserText.Title;
        Width = 1100;
        Height = 760;
        MinWidth = 720;
        MinHeight = 520;
        BuildSetupView();
        BuildMainView();
        Content = new Panel { Children = { setupView, mainView } };
        chosenFolder = settings.CorpusPath;
        ShowSetup("");
        if (chosenFolder is not null && settings.ApprovedProviders.Contains(Workspace.Provider))
            OpenWorkspace(chosenFolder);
    }

    private void BuildSetupView()
    {
        var chooseButton = CreateButton("ChooseFolderButton", UserText.ChooseFolder);
        chooseButton.Click += async (_, _) =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = UserText.SetupHeading });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            {
                chosenFolder = path;
                ShowSetup("");
            }
        };
        consentButton.Click += (_, _) =>
        {
            if (chosenFolder is null)
                return;
            if (!settings.ApprovedProviders.Contains(Workspace.Provider))
                settings.ApprovedProviders.Add(Workspace.Provider);
            OpenWorkspace(chosenFolder);
        };
        setupView.Child = new StackPanel
        {
            Spacing = 16,
            MaxWidth = 640,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = UserText.SetupHeading, FontSize = 24, FontWeight = FontWeight.SemiBold },
                CreateText(UserText.SetupExplanation),
                chooseButton,
                folderText,
                CreateText(UserText.ConsentText),
                consentButton,
                setupError
            }
        };
    }

    private void BuildMainView()
    {
        readOnlyBanner.Child = readOnlyText;
        Grid.SetColumnSpan(readOnlyBanner, 2);
        mainView.Children.Add(readOnlyBanner);

        var newTaskButton = CreateButton("NewTaskButton", UserText.NewTask);
        newTaskButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        newTaskButton.Click += (_, _) =>
        {
            SelectTask(null);
            composer.TextArea.Focus();
        };
        changeFolderButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        changeFolderButton.Click += (_, _) => ShowSetup("");
        AutomationProperties.SetName(taskList, UserText.TaskListLabel);
        taskList.SelectionChanged += (_, _) =>
        {
            if (!refreshingList && taskList.SelectedItem is ListBoxItem { Tag: string id })
                SelectTask(id);
        };
        var sidebar = new Grid { RowDefinitions = new("Auto,*,Auto,Auto"), RowSpacing = 8, Margin = new(12) };
        Place(sidebar, newTaskButton, 0);
        Place(sidebar, taskList, 1);
        Place(sidebar, privateControlsText, 2);
        Place(sidebar, changeFolderButton, 3);
        Place(mainView, sidebar, 1);

        scroll.Content = new StackPanel { Spacing = 12, Margin = new(0, 0, 14, 0), Children = { transcript, cards } };
        sendButton.Classes.Add("accent");
        sendButton.Click += (_, _) => SendRequest();
        stopButton.Click += (_, _) => Workspace?.Stop();
        continueButton.Click += (_, _) => ContinueTask();
        composer.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Enter || args.KeyModifiers != KeyModifiers.Control)
                return;
            args.Handled = true;
            if (sendButton.IsEnabled)
                SendRequest();
        }, RoutingStrategies.Tunnel);

        AutomationProperties.SetName(modelChoice, UserText.ModelLabel);
        foreach (var model in Workspace.Models)
            modelChoice.Items.Add(new ComboBoxItem { Content = UserText.DescribeModel(model), Tag = model });
        modelChoice.SelectedIndex = Math.Max(0, Array.IndexOf(Workspace.Models, settings.Model));
        modelChoice.SelectionChanged += (_, _) =>
        {
            settings.Model = SelectedModel;
            Try(settings.Save);
        };
        AutomationProperties.SetName(operationChoice, UserText.OperationLabel);
        operationChoice.Items.Add(new ComboBoxItem { Content = UserText.Discussion, Tag = Operation.Discussion });
        operationChoice.Items.Add(new ComboBoxItem { Content = UserText.CurrentLore, Tag = Operation.VerifiedCurrentLore });
        operationChoice.SelectedIndex = 0;

        var statusRow = new DockPanel { Children = { continueButton, stopButton, statusText } };
        DockPanel.SetDock(continueButton, Dock.Right);
        DockPanel.SetDock(stopButton, Dock.Right);
        statusText.VerticalAlignment = VerticalAlignment.Center;
        var actions = new DockPanel { Children = { sendButton, new WrapPanel { Children = { modelChoice, operationChoice, historyCheckBox } } } };
        DockPanel.SetDock(sendButton, Dock.Right);
        foreach (var control in new Control[] { modelChoice, operationChoice })
            control.Margin = new(0, 0, 8, 0);
        var hint = CreateText(UserText.ComposerHint);
        hint.Opacity = 0.75;
        hint.FontSize = 12;

        var conversation = new Grid { RowDefinitions = new("*,Auto,Auto,Auto,Auto,Auto"), RowSpacing = 8, Margin = new(4, 12, 12, 12) };
        Place(conversation, scroll, 0);
        Place(conversation, statusRow, 1);
        Place(conversation, errorText, 2);
        Place(conversation, WrapEditor(composer), 3);
        Place(conversation, hint, 4);
        Place(conversation, actions, 5);
        Place(mainView, conversation, 1);
        Grid.SetColumn(conversation, 1);
    }

    private string SelectedModel => (string)((ComboBoxItem)modelChoice.SelectedItem!).Tag!;

    private void ShowSetup(string error)
    {
        mainView.IsVisible = false;
        setupView.IsVisible = true;
        folderText.Text = chosenFolder ?? UserText.NoFolder;
        consentButton.IsEnabled = chosenFolder is not null;
        consentButton.Content = settings.ApprovedProviders.Contains(Workspace.Provider) ? UserText.OpenButton : UserText.ConsentButton;
        ShowError(setupError, error);
    }

    // The caller must have the user's agreement to send lore; without it the setup view stays open.
    internal void OpenWorkspace(string corpusPath)
    {
        chosenFolder = corpusPath;
        if (!settings.ApprovedProviders.Contains(Workspace.Provider))
        {
            ShowSetup("");
            return;
        }

        if (Workspace is null || Path.GetFullPath(corpusPath) != Path.GetFullPath(Workspace.CorpusPath))
        {
            try
            {
                var opened = new Workspace(corpusPath, settings, openSession);
                Workspace?.Dispose();
                Workspace = opened;
            }
            catch (Exception exception)
            {
                ShowSetup(UserText.DescribeError(exception));
                return;
            }

            Workspace.Changed += Refresh;
            Workspace.RunFailed += exception =>
            {
                // Model and host failures are already recorded in the task and explained by its status.
                if (exception is not (ModelException or CoreException))
                    ShowError(errorText, UserText.DescribeError(exception));
            };
            privateControlsText.Text = UserText.DescribePrivateControls(Workspace.PrivateControls);
            privateControlsText.IsVisible = Workspace.PrivateControls.Count > 0;
            selectedId = null;
            drafts.Clear();
            composer.Text = "";
        }

        setupView.IsVisible = false;
        mainView.IsVisible = true;
        ShowError(errorText, "");
        Refresh();
    }

    private void SelectTask(string? id)
    {
        if (id == selectedId)
            return;
        drafts[selectedId ?? ""] = composer.Text;
        selectedId = id;
        composer.Text = drafts.GetValueOrDefault(id ?? "", "");
        composer.Document.UndoStack.ClearAll();
        historyCheckBox.IsChecked = false;
        ShowError(errorText, "");
        Refresh();
        scroll.ScrollToEnd();
    }

    private void SendRequest()
    {
        if (Workspace is null)
            return;
        var text = composer.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            ShowError(errorText, UserText.EmptyRequest);
            return;
        }

        var operation = (Operation)((ComboBoxItem)operationChoice.SelectedItem!).Tag!;
        Try(() =>
        {
            var id = Workspace.Ask(selectedId, text, operation, historyCheckBox.IsChecked == true, SelectedModel);
            drafts.Remove(selectedId ?? "");
            selectedId = id;
            composer.Text = "";
            composer.Document.UndoStack.ClearAll();
            historyCheckBox.IsChecked = false;
        });
        Refresh();
        scroll.ScrollToEnd();
    }

    private void ContinueTask()
    {
        if (Workspace is null || selectedId is null)
            return;
        Try(() =>
        {
            Workspace.Continue(selectedId, historyCheckBox.IsChecked == true, SelectedModel);
            historyCheckBox.IsChecked = false;
        });
        Refresh();
    }

    private void Refresh()
    {
        if (Workspace is null || closing)
            return;
        var atEnd = scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 24;
        var state = selectedId is null ? null : Workspace.GetState(selectedId);
        RefreshTaskList();
        RefreshTranscript(state);
        RefreshCards(state);
        RefreshStatus(state);
        if (atEnd)
            Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Background);
    }

    private void RefreshTaskList()
    {
        refreshingList = true;
        try
        {
            // The store lists tasks in the order in which they were created.
            var tasks = Workspace!.Tasks.Reverse().ToArray();
            while (taskList.Items.Count > tasks.Length)
                taskList.Items.RemoveAt(taskList.Items.Count - 1);
            for (var index = 0; index < tasks.Length; index++)
            {
                if (index == taskList.Items.Count)
                    taskList.Items.Add(new ListBoxItem
                    {
                        Content = new StackPanel
                        {
                            Children =
                            {
                                new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis },
                                new TextBlock { FontSize = 12, Opacity = 0.75 }
                            }
                        }
                    });
                var item = (ListBoxItem)taskList.Items[index]!;
                var lines = ((StackPanel)item.Content!).Children;
                item.Tag = tasks[index].Id;
                ((TextBlock)lines[0]).Text = Workspace.ReadTitle(tasks[index]);
                ((TextBlock)lines[1]).Text = UserText.DescribeShortStatus(tasks[index], Workspace.RunningTaskId == tasks[index].Id);
            }

            taskList.SelectedIndex = Array.FindIndex(tasks, task => task.Id == selectedId);
        }
        finally
        {
            refreshingList = false;
        }
    }

    private void RefreshTranscript(TaskState? state)
    {
        var key = state is null ? "" : string.Join('|', state.Id, state.Messages.Count, state.Answers.Count,
            state.Answers.Count(answer => answer.InputsChanged));
        if (key == transcriptKey && transcript.Children.Count > 0)
            return;
        transcriptKey = key;
        transcript.Children.Clear();
        if (state is null)
        {
            transcript.Children.Add(CreateText(UserText.NewTaskHeading));
            return;
        }

        foreach (var entry in Workspace!.ReadTranscript(state))
            transcript.Children.Add(entry.Answer is null ? CreateRequest(entry) : CreateAnswer(entry));
    }

    private static Border CreateRequest(TranscriptEntry entry) => new()
    {
        Background = accent,
        CornerRadius = new(6),
        Padding = new(12, 8),
        Child = new StackPanel
        {
            Spacing = 4,
            Children = { new TextBlock { Text = UserText.You, FontWeight = FontWeight.SemiBold }, CreateSelectableText(entry.Text) }
        }
    };

    private static StackPanel CreateAnswer(TranscriptEntry entry)
    {
        var panel = new StackPanel { Spacing = 6, Margin = new(12, 0), Children = { CreateSelectableText(entry.Text) } };
        if (entry.Answer!.InputsChanged)
            panel.Children.Add(new Border { Background = warning, Padding = new(8, 4), Child = CreateText(UserText.InputsChanged) });
        panel.Children.Add(new TextBlock { Text = UserText.Unverified, FontSize = 12, FontWeight = FontWeight.SemiBold });
        if (entry.Sources.Count == 0)
            panel.Children.Add(new TextBlock { Text = UserText.NoSources, FontSize = 12 });
        else
            panel.Children.Add(new Expander
            {
                Header = UserText.DescribeSources(entry.Sources.Count),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = CreateSelectableText(string.Join('\n', entry.Sources))
            });
        return panel;
    }

    // Existing cards are kept, because the user may be editing the text in them.
    private void RefreshCards(TaskState? state)
    {
        var pending = new Dictionary<string, Func<Control>>();
        if (state is not null && !Workspace!.IsReadOnly)
        {
            foreach (var gap in state.Requirements.Where(item => item.Kind == RequirementKind.DECISION_GAP
                && item.Status != RequirementStatus.CLOSED))
                pending[gap.Id] = () => CreateGapCard(state.Id, gap);
            foreach (var premise in state.Premises.Where(item => item.Status == PremiseStatus.PROPOSAL))
                if (premise.Canon)
                    pending[premise.Id] = () => CreateCanonCard(state.Id, premise);
                else if (premise.Provenance == Premise.ModelProposal)
                    pending[premise.Id] = () => CreateProposalCard(state.Id, premise);
        }

        foreach (var id in visibleCards.Keys.Where(id => !pending.ContainsKey(id)).ToArray())
        {
            cards.Children.Remove(visibleCards[id]);
            visibleCards.Remove(id);
        }

        foreach (var (id, create) in pending)
            if (!visibleCards.ContainsKey(id))
            {
                visibleCards[id] = create();
                cards.Children.Add(visibleCards[id]);
            }
    }

    private Border CreateGapCard(string taskId, Requirement gap)
    {
        var editor = CreateEditor("GapEditor", UserText.GapAnswerLabel, 44, 140);
        var alternatives = new WrapPanel();
        foreach (var alternative in gap.Alternatives)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = alternative, TextWrapping = TextWrapping.Wrap },
                Margin = new(0, 0, 8, 8)
            };
            button.Click += (_, _) => editor.Text = alternative;
            alternatives.Children.Add(button);
        }

        var answerButton = CreateButton("AnswerGapButton", UserText.AnswerGap);
        answerButton.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(editor.Text))
                ShowError(errorText, UserText.EmptyAnswer);
            else
                Apply(() => Workspace!.AnswerGap(taskId, gap.Id, editor.Text));
        };
        return CreateCard(UserText.GapHeading, CreateSelectableText(gap.Question), alternatives, WrapEditor(editor), answerButton);
    }

    private Border CreateCanonCard(string taskId, Premise premise)
    {
        var editor = CreateEditor("CanonEditor", UserText.CanonLabel, 44, 200);
        editor.Text = premise.Text;
        var confirmButton = CreateButton("ConfirmCanonButton", UserText.ConfirmCanon);
        confirmButton.Click += (_, _) => Apply(() => Workspace!.ConfirmCanon(taskId, premise.Id, editor.Text));
        var discardButton = CreateButton("DiscardCanonButton", UserText.Discard);
        discardButton.Click += (_, _) => Apply(() => Workspace!.RejectPremise(taskId, premise.Id));
        return CreateCard(UserText.CanonHeading, CreateText(UserText.CanonExplanation), WrapEditor(editor), CreateRow(confirmButton, discardButton));
    }

    private Border CreateProposalCard(string taskId, Premise premise)
    {
        var acceptButton = CreateButton("AcceptProposalButton", UserText.AcceptProposal);
        acceptButton.Click += (_, _) => Apply(() => Workspace!.AcceptProposal(taskId, premise.Id));
        var rejectButton = CreateButton("RejectProposalButton", UserText.RejectProposal);
        rejectButton.Click += (_, _) => Apply(() => Workspace!.RejectPremise(taskId, premise.Id));
        return CreateCard(UserText.ProposalHeading, CreateSelectableText(premise.Text), CreateText(UserText.ProposalExplanation),
            CreateRow(acceptButton, rejectButton));
    }

    private void RefreshStatus(TaskState? state)
    {
        var workspace = Workspace!;
        var running = workspace.RunningTaskId is not null;
        var runningHere = running && workspace.RunningTaskId == selectedId;
        readOnlyBanner.IsVisible = workspace.IsReadOnly;
        readOnlyText.Text = workspace.IsReadOnly ? UserText.DescribeReadOnly(workspace.Diagnostics) : "";
        statusText.Text = runningHere ? UserText.DescribeProgress(workspace.CompletedSteps)
            : running ? UserText.BusyElsewhere : state is null ? "" : UserText.DescribeStatus(state);
        stopButton.IsVisible = running;
        var openGap = state?.Requirements.Any(item => item.Kind == RequirementKind.DECISION_GAP
            && item.Status != RequirementStatus.CLOSED) == true;
        continueButton.IsVisible = !running && !workspace.IsReadOnly && state is not null && state.Execution != Execution.DONE
            && !(state.Execution == Execution.WAITING_USER && openGap);
        sendButton.IsEnabled = !running && !workspace.IsReadOnly;
        changeFolderButton.IsEnabled = !running;
        operationChoice.IsVisible = state is null;
    }

    private void Apply(Func<Result> action) => Try(() =>
    {
        var result = action();
        if (!result.IsSuccess)
            throw new CoreException(result.Errors[0].Code, result.Errors[0].Parameter);
    });

    private void Try(Action action)
    {
        try
        {
            ShowError(errorText, "");
            action();
        }
        catch (Exception exception)
        {
            ShowError(errorText, UserText.DescribeError(exception));
        }
    }

    // A running turn is stopped and saved before the store is closed.
    protected override async void OnClosing(WindowClosingEventArgs args)
    {
        base.OnClosing(args);
        if (args.Cancel || Workspace is null || closing)
            return;
        closing = true;
        if (Workspace.RunningTaskId is null)
        {
            Workspace.Dispose();
            return;
        }

        args.Cancel = true;
        await Workspace.CloseAsync();
        Close();
    }

    private static void ShowError(TextBlock block, string text)
    {
        block.Text = text;
        block.IsVisible = text.Length > 0;
    }

    private static void Place(Grid grid, Control control, int row)
    {
        Grid.SetRow(control, row);
        grid.Children.Add(control);
    }

    private static TextBlock CreateErrorText() => new()
    {
        Name = "ErrorText",
        TextWrapping = TextWrapping.Wrap,
        Background = warning,
        Padding = new(8, 4)
    };

    private static TextBlock CreateText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static SelectableTextBlock CreateSelectableText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 22 };

    private static Button CreateButton(string name, string text) => new() { Name = name, Content = text };

    private static StackPanel CreateRow(params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.AddRange(controls);
        return row;
    }

    private static Border CreateCard(string heading, params Control[] content)
    {
        var panel = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = heading, FontWeight = FontWeight.SemiBold } } };
        panel.Children.AddRange(content);
        return new() { BorderBrush = border, BorderThickness = new(1), CornerRadius = new(6), Padding = new(12), Child = panel };
    }

    // TextBox is not used for prose: it undoes one key at a time, which breaks external Vietnamese input methods.
    private static TextEditor CreateEditor(string name, string label, double minimumHeight, double maximumHeight)
    {
        var editor = new TextEditor
        {
            Name = name,
            WordWrap = true,
            FontSize = 15,
            FontFamily = FontFamily.Default,
            MinHeight = minimumHeight,
            MaxHeight = maximumHeight,
            Padding = new(8, 6)
        };
        AutomationProperties.SetName(editor, label);
        TypingUndo.Attach(editor);
        return editor;
    }

    private static Border WrapEditor(TextEditor editor) => new() { BorderBrush = border, BorderThickness = new(1), CornerRadius = new(4), Child = editor };
}
