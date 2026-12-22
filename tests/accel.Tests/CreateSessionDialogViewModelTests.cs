namespace Accel.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using Accel.App.ViewModels;
using Accel.Metrics;
using Accel.Orchestration;
using Accel.Settings;
using Xunit;

/// <summary>
/// P2-T6: unit tests for <see cref="CreateSessionDialogViewModel"/> - the "Create session" dialog's
/// ViewModel. Covers GUID uniqueness per confirm, argv built as a real array (never a re-split
/// string), model/effort selections mapping to <see cref="ModelBadgeTable"/>/<see cref="EffortBarLevel"/>'s
/// exact vocabularies, and the advanced-args warning text existing. The one test that actually
/// launches a process (<see cref="Confirm_ActuallyStartsAPtySession"/>) points the launch at
/// <c>cmd.exe</c> via the constructor's <c>specBuilder</c> seam - the same "controllable child,
/// never claude.exe" rule <c>PtySessionSmokeTest</c> uses - so this proves a real
/// <see cref="PtySession"/> starts successfully off this ViewModel's argv, without ever touching a
/// real `claude` process.
/// </summary>
public class CreateSessionDialogViewModelTests
{
    private static string CmdPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");

    // ---------------------------------------------------------------------------------------------
    // Vocabulary: the dialog offers exactly the catalog it was given (defaulting to
    // ModelCatalog.BuiltIn), never a second, independently maintained list.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void ModelFamilies_DefaultsToTheBuiltInCatalog()
    {
        var viewModel = new CreateSessionDialogViewModel();
        Assert.Equal(ModelCatalog.BuiltIn.Entries.Select(e => e.CliValue), viewModel.ModelFamilies);
    }

    [Fact]
    public void ModelFamilies_ComesFromTheSuppliedCatalog_NotAHardcodedList()
    {
        // A lineup that shares nothing with Accel's built-in table: exactly what discovery can return
        // after a Claude Code release, and what the dialog used to be incapable of showing.
        var viewModel = new CreateSessionDialogViewModel(catalog: Catalog(
            new ModelCatalogEntry("Nimbus", "Nimbus 9", "fictional", new[] { "low", "high" })));

        Assert.Equal(new[] { "Nimbus" }, viewModel.ModelFamilies);
        Assert.Equal("Nimbus", viewModel.SelectedModelFamily);
    }

    [Fact]
    public void EffortLevels_IsTheSelectedModelsOwnLadder_NotOneSharedVocabulary()
    {
        var viewModel = new CreateSessionDialogViewModel(catalog: Catalog(
            new ModelCatalogEntry("Short", "Short", null, new[] { "low", "medium" }),
            new ModelCatalogEntry("Long", "Long", null, new[] { "low", "medium", "high", "xhigh", "max", "ultracode" })));

        viewModel.SelectedModelFamily = "Short";
        Assert.Equal(new[] { "low", "medium" }, viewModel.EffortLevels);

        viewModel.SelectedModelFamily = "Long";
        Assert.Equal(6, viewModel.EffortLevels.Count);
    }

    [Fact]
    public void DefaultSelections_AreValidMembersOfTheirVocabularies()
    {
        var viewModel = new CreateSessionDialogViewModel();
        Assert.Contains(viewModel.SelectedModelFamily, viewModel.ModelFamilies);
        Assert.Contains(viewModel.SelectedEffortLevel, viewModel.EffortLevels);
    }

    /// <summary>
    /// Entry order is ascending capability, so <c>Entries[0]</c> is the <i>least</i> capable model -
    /// picking it as the default would open the dialog on Haiku. With nothing discovered and nothing
    /// configured, the fallback preference must win instead.
    /// </summary>
    [Fact]
    public void DefaultModel_WithNothingConfigured_IsNotSimplyTheFirstEntry()
    {
        var viewModel = new CreateSessionDialogViewModel();
        Assert.Equal("sonnet", viewModel.SelectedModelFamily);
    }

    [Fact]
    public void DefaultModelAndEffort_AreWhatClaudeCodeItselfWouldRun_OverTheSettingsFile()
    {
        var catalog = new ModelCatalog(
            new[]
            {
                new ModelCatalogEntry("claude-sonnet-5-6", "Sonnet 5.6", null, new[] { "low", "medium", "high" }, "sonnet"),
                new ModelCatalogEntry("claude-sonnet-5-5", "Sonnet 5.5", null, new[] { "low", "medium", "high" }),
            },
            ModelCatalogSource.Discovered,
            DefaultModel: "claude-sonnet-5-5",
            DefaultEffort: "high");

        var viewModel = new CreateSessionDialogViewModel(
            catalog: catalog, userDefaults: new UserModelDefaults("sonnet", "medium"));

        Assert.Equal("claude-sonnet-5-5", viewModel.SelectedModelFamily);
        Assert.Equal("high", viewModel.SelectedEffortLevel);
    }

    // ---------------------------------------------------------------------------------------------
    // The user's own settings.json defaults, which the dialog used to ignore in favour of a
    // hardcoded Sonnet/medium.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void UserDefaults_AreUsedAsTheInitialSelection()
    {
        var viewModel = new CreateSessionDialogViewModel(
            userDefaults: new UserModelDefaults("Opus", "xhigh"));

        Assert.Equal("opus", viewModel.SelectedModelFamily);
        Assert.Equal("xhigh", viewModel.SelectedEffortLevel);
    }

    [Fact]
    public void UserDefaults_ModelTheCatalogDoesNotOffer_FallsBackWithoutThrowing()
    {
        var viewModel = new CreateSessionDialogViewModel(
            catalog: Catalog(new ModelCatalogEntry("Sonnet", "Sonnet 5", null, new[] { "low", "medium" })),
            userDefaults: new UserModelDefaults("SomeRetiredModel", "medium"));

        Assert.Equal("Sonnet", viewModel.SelectedModelFamily);
    }

    [Fact]
    public void UserDefaults_EffortTheSelectedModelDoesNotOffer_IsNotSelected()
    {
        // Sending a tier outside the model's ladder would just be clamped silently by the CLI, so the
        // dialog must never start out holding one.
        var viewModel = new CreateSessionDialogViewModel(
            catalog: Catalog(new ModelCatalogEntry("Sonnet", "Sonnet 5", null, new[] { "low", "medium" })),
            userDefaults: new UserModelDefaults("Sonnet", "ultracode"));

        Assert.Contains(viewModel.SelectedEffortLevel, viewModel.EffortLevels);
    }

    // ---------------------------------------------------------------------------------------------
    // Some models have no effort concept at all (ModelEffortTable) - the dialog must reflect that
    // instead of pretending every model sits on the same ladder.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void EffortSupported_FollowsWhatTheCatalogSaysOfTheSelectedModel()
    {
        var viewModel = new CreateSessionDialogViewModel(catalog: WithAndWithoutEffort())
        {
            SelectedModelFamily = "claude-haiku-4-5",
        };
        Assert.False(viewModel.EffortSupported);

        viewModel.SelectedModelFamily = "claude-opus-5-6";
        Assert.True(viewModel.EffortSupported);
    }

    /// <summary>
    /// Switching models must not leave a tier selected that the new model does not have - the bug the
    /// per-model ladder introduces if the selection is not re-validated on change.
    /// </summary>
    [Fact]
    public void SwitchingModel_SnapsAnOutOfRangeEffortIntoTheNewModelsLadder()
    {
        var viewModel = new CreateSessionDialogViewModel(catalog: Catalog(
            new ModelCatalogEntry("Long", "Long", null, new[] { "low", "medium", "high", "xhigh", "max", "ultracode" }),
            new ModelCatalogEntry("Short", "Short", null, new[] { "low", "medium" })));

        viewModel.SelectedModelFamily = "Long";
        viewModel.SelectedEffortLevel = "ultracode";

        viewModel.SelectedModelFamily = "Short";

        Assert.Contains(viewModel.SelectedEffortLevel, viewModel.EffortLevels);
        Assert.NotEqual("ultracode", viewModel.SelectedEffortLevel);
    }

    [Fact]
    public void SwitchingModel_KeepsAnEffortTheNewModelAlsoHas()
    {
        var viewModel = new CreateSessionDialogViewModel(catalog: Catalog(
            new ModelCatalogEntry("A", "A", null, new[] { "low", "medium", "high" }),
            new ModelCatalogEntry("B", "B", null, new[] { "low", "medium", "high" })));

        viewModel.SelectedModelFamily = "A";
        viewModel.SelectedEffortLevel = "high";
        viewModel.SelectedModelFamily = "B";

        Assert.Equal("high", viewModel.SelectedEffortLevel);
    }

    [Fact]
    public void BuildArguments_ModelWithoutEffort_OmitsEffortEvenWhenOneIsSelected()
    {
        var viewModel = new CreateSessionDialogViewModel(catalog: WithAndWithoutEffort())
        {
            SelectedModelFamily = "claude-haiku-4-5",
            SelectedEffortLevel = "high",
        };

        var arguments = viewModel.BuildArguments(Guid.NewGuid());

        Assert.Contains("--model", arguments);
        Assert.DoesNotContain("--effort", arguments);
    }

    // ---------------------------------------------------------------------------------------------
    // GUID uniqueness.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void BuildArguments_DifferentGuidsProduceDifferentSessionIdArguments()
    {
        var viewModel = new CreateSessionDialogViewModel();

        var first = viewModel.BuildArguments(Guid.NewGuid());
        var second = viewModel.BuildArguments(Guid.NewGuid());

        Assert.NotEqual(first[1], second[1]); // element 1 is the session-id value
    }

    [Fact]
    public void Confirm_GeneratesAFreshUniqueGuidEachTime()
    {
        var seen = new HashSet<Guid>();
        var viewModel = new CreateSessionDialogViewModel(
            specBuilder: (arguments, workingDirectory) => FakeSpec(),
            sessionStarter: FakeStarter);

        for (var i = 0; i < 25; i++)
        {
            viewModel.ConfirmCommand.Execute(null);
            Assert.Null(viewModel.ErrorMessage);
            Assert.NotNull(viewModel.LastGeneratedSessionId);
            Assert.True(seen.Add(viewModel.LastGeneratedSessionId!.Value), "Session GUID was reused across confirms.");
            viewModel.LastStartedSession!.Dispose();
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Argv is a real array: the session-id/name/model/effort/extra-args shape, and (the load-bearing
    // case) an extra-arg value containing a space must arrive as ONE array element, never re-split.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void BuildArguments_HasSessionIdAndNameFirstPerLockedInDecision3()
    {
        var viewModel = new CreateSessionDialogViewModel { DisplayName = "my session" };
        var sessionId = Guid.NewGuid();

        var arguments = viewModel.BuildArguments(sessionId);

        Assert.Equal("--session-id", arguments[0]);
        Assert.Equal(sessionId.ToString(), arguments[1]);
        Assert.Equal("--name", arguments[2]);
        Assert.Equal("my session", arguments[3]);
    }

    [Fact]
    public void BuildArguments_IncludesSelectedModelAndEffort()
    {
        var viewModel = new CreateSessionDialogViewModel
        {
            SelectedModelFamily = "Opus",
            SelectedEffortLevel = "high",
        };

        var arguments = viewModel.BuildArguments(Guid.NewGuid());

        Assert.Contains("--model", arguments);
        Assert.Equal("Opus", arguments[Array.IndexOf(arguments, "--model") + 1]);
        Assert.Contains("--effort", arguments);
        Assert.Equal("high", arguments[Array.IndexOf(arguments, "--effort") + 1]);
    }

    [Fact]
    public void BuildArguments_DefaultPermissionMode_AddsNoPermissionModeFlag()
    {
        var viewModel = new CreateSessionDialogViewModel();

        var arguments = viewModel.BuildArguments(Guid.NewGuid());

        Assert.DoesNotContain("--permission-mode", arguments);
    }

    [Fact]
    public void BuildArguments_SelectedPermissionMode_AppearsBeforeExtraArgsTail()
    {
        var viewModel = new CreateSessionDialogViewModel
        {
            SelectedPermissionMode = Accel.App.Services.PermissionModeOption.BypassPermissions,
            ExtraArgsText = "--add-dir C:\\repo",
        };

        var arguments = viewModel.BuildArguments(Guid.NewGuid());

        Assert.Contains("--permission-mode", arguments);
        Assert.Equal("bypassPermissions", arguments[Array.IndexOf(arguments, "--permission-mode") + 1]);
        Assert.True(
            Array.IndexOf(arguments, "--permission-mode") < Array.IndexOf(arguments, "--add-dir"),
            "The combo-driven flag must precede the free-text extra-args tail.");
    }

    [Fact]
    public void SelectedPermissionModeChoice_ReflectsAndUpdatesSelectedPermissionMode()
    {
        var viewModel = new CreateSessionDialogViewModel();

        Assert.Equal(Accel.App.Services.PermissionModeOption.None, viewModel.SelectedPermissionModeChoice.Value);

        viewModel.SelectedPermissionModeChoice = viewModel.PermissionModeChoices[2]; // BypassPermissions

        Assert.Equal(Accel.App.Services.PermissionModeOption.BypassPermissions, viewModel.SelectedPermissionMode);
    }

    [Fact]
    public void BuildArguments_ExtraArgValueContainingASpace_IsNotReSplit()
    {
        var viewModel = new CreateSessionDialogViewModel
        {
            ExtraArgsText = "--add-dir \"C:\\some path\\with spaces\"",
        };

        var arguments = viewModel.BuildArguments(Guid.NewGuid());

        // The path (one logical value) must appear as exactly one array element.
        Assert.Contains(@"C:\some path\with spaces", arguments);
        Assert.DoesNotContain("path", arguments); // would appear as its own element if naively re-split
    }

    [Fact]
    public void BuildArguments_ExtraArgsAppendAfterModelAndEffort()
    {
        var viewModel = new CreateSessionDialogViewModel
        {
            ExtraArgsText = "--permission-mode bypassPermissions",
        };

        var arguments = viewModel.BuildArguments(Guid.NewGuid());

        Assert.Equal("--permission-mode", arguments[^2]);
        Assert.Equal("bypassPermissions", arguments[^1]);
    }

    [Fact]
    public void BuildArguments_ReturnsARealArrayNotAConcatenatedString()
    {
        var viewModel = new CreateSessionDialogViewModel { DisplayName = "a b" };
        IReadOnlyList<string> arguments = viewModel.BuildArguments(Guid.NewGuid());

        // Each element is independently addressable and the display name (which itself contains a
        // space) is exactly one element - proof this is argv, not a single joined command string.
        Assert.IsType<string[]>(arguments);
        Assert.Equal("a b", arguments[3]);
        Assert.DoesNotContain(arguments, element => element.Contains(' ') && element != "a b");
    }

    // ---------------------------------------------------------------------------------------------
    // Advanced-args warning.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void AdvancedArgsWarning_FlagsTheFieldAsTrustedUnvalidatedInput()
    {
        Assert.Contains("not validated", CreateSessionDialogViewModel.AdvancedArgsWarning, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("dangerously", CreateSessionDialogViewModel.AdvancedArgsWarning, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------------------------------------
    // Confirm/Cancel lifecycle.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Cancel_RaisesRequestCloseWithFalseAndNeverStartsASession()
    {
        var starterCalled = false;
        var viewModel = new CreateSessionDialogViewModel(
            specBuilder: (arguments, workingDirectory) => FakeSpec(),
            sessionStarter: spec => { starterCalled = true; return FakeStarter(spec); });

        bool? confirmedResult = null;
        viewModel.RequestClose += (_, confirmed) => confirmedResult = confirmed;

        viewModel.CancelCommand.Execute(null);

        Assert.False(confirmedResult);
        Assert.False(starterCalled);
        Assert.Null(viewModel.LastStartedSession);
    }

    [Fact]
    public void Confirm_Failure_SetsErrorMessageAndDoesNotRaiseRequestClose()
    {
        var viewModel = new CreateSessionDialogViewModel(
            specBuilder: (arguments, workingDirectory) => throw new PtySessionLaunchException("boom"));

        var closeRaised = false;
        viewModel.RequestClose += (_, _) => closeRaised = true;

        viewModel.ConfirmCommand.Execute(null);

        Assert.False(closeRaised);
        Assert.Equal("boom", viewModel.ErrorMessage);
        Assert.Null(viewModel.LastStartedSession);
    }

    [Fact]
    public void Confirm_Success_RaisesRequestCloseWithTrueAndSetsLastStartedSession()
    {
        var viewModel = new CreateSessionDialogViewModel(
            specBuilder: (arguments, workingDirectory) => FakeSpec(),
            sessionStarter: FakeStarter);

        bool? confirmedResult = null;
        viewModel.RequestClose += (_, confirmed) => confirmedResult = confirmed;

        viewModel.ConfirmCommand.Execute(null);

        Assert.True(confirmedResult);
        Assert.NotNull(viewModel.LastStartedSession);
        viewModel.LastStartedSession!.Dispose();
    }

    // ---------------------------------------------------------------------------------------------
    // Real end-to-end proof: an actual PtySession starts off this ViewModel's argv, using cmd.exe as
    // the controllable stand-in for claude.exe (same rule PtySessionSmokeTest follows).
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Confirm_ActuallyStartsAPtySession()
    {
        var viewModel = new CreateSessionDialogViewModel(
            specBuilder: (arguments, workingDirectory) => new PtyLaunchSpec
            {
                ExecutablePath = CmdPath(),
                Arguments = arguments,
                WorkingDirectory = workingDirectory ?? Path.GetTempPath(),
            })
        {
            DisplayName = "smoke test session",
            SelectedModelFamily = "Sonnet",
            SelectedEffortLevel = "medium",
            ExtraArgsText = "--fake-flag \"value with space\"",
        };

        viewModel.ConfirmCommand.Execute(null);

        Assert.Null(viewModel.ErrorMessage);
        Assert.NotNull(viewModel.LastStartedSession);
        Assert.NotNull(viewModel.LastLaunchSpec);

        // Prove the argv actually reached the spec unmangled, including the quoted, space-containing
        // extra-arg value.
        Assert.Contains("value with space", viewModel.LastLaunchSpec!.Arguments);
        Assert.True(viewModel.LastStartedSession!.ProcessId > 0);

        viewModel.LastStartedSession.Dispose();
    }

    private static PtyLaunchSpec FakeSpec() => new()
    {
        ExecutablePath = CmdPath(),
        Arguments = new[] { "/c", "exit" },
        WorkingDirectory = Path.GetTempPath(),
    };

    private static PtySession FakeStarter(PtyLaunchSpec spec) => PtySession.Start(spec);

    // ---------------------------------------------------------------------------------------------
    // Working directory: pre-filled from panel A's selection, still overridable via Browse or direct
    // text entry, and validated before a launch is attempted.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void InitialWorkingDirectory_PreFillsWorkingDirectory()
    {
        var viewModel = new CreateSessionDialogViewModel(initialWorkingDirectory: @"C:\projects\selected-root");

        Assert.Equal(@"C:\projects\selected-root", viewModel.WorkingDirectory);
    }

    [Fact]
    public void NoInitialWorkingDirectory_LeavesWorkingDirectoryNull()
    {
        var viewModel = new CreateSessionDialogViewModel();

        Assert.Null(viewModel.WorkingDirectory);
    }

    [Fact]
    public void BrowseWorkingDirectoryCommand_UpdatesWorkingDirectory_WhenAFolderIsPicked()
    {
        var picker = new FakeFolderPicker(@"C:\browsed\folder");
        var viewModel = new CreateSessionDialogViewModel(folderPicker: picker)
        {
            WorkingDirectory = @"C:\projects\selected-root",
        };

        viewModel.BrowseWorkingDirectoryCommand.Execute(null);

        Assert.Equal(@"C:\browsed\folder", viewModel.WorkingDirectory);
    }

    [Fact]
    public void BrowseWorkingDirectoryCommand_LeavesWorkingDirectoryUnchanged_WhenCancelled()
    {
        var picker = new FakeFolderPicker(null);
        var viewModel = new CreateSessionDialogViewModel(folderPicker: picker)
        {
            WorkingDirectory = @"C:\projects\selected-root",
        };

        viewModel.BrowseWorkingDirectoryCommand.Execute(null);

        Assert.Equal(@"C:\projects\selected-root", viewModel.WorkingDirectory);
    }

    [Fact]
    public void Confirm_WorkingDirectoryDoesNotExist_SetsErrorMessageAndNeverStartsASession()
    {
        var starterCalled = false;
        var viewModel = new CreateSessionDialogViewModel(
            specBuilder: (arguments, workingDirectory) => FakeSpec(),
            sessionStarter: spec => { starterCalled = true; return FakeStarter(spec); })
        {
            WorkingDirectory = @"C:\this\path\does\not\exist\accel-test",
        };

        var closeRaised = false;
        viewModel.RequestClose += (_, _) => closeRaised = true;

        viewModel.ConfirmCommand.Execute(null);

        Assert.False(closeRaised);
        Assert.False(starterCalled);
        Assert.Null(viewModel.LastStartedSession);
        Assert.Contains(@"C:\this\path\does\not\exist\accel-test", viewModel.ErrorMessage);
    }

    [Fact]
    public void Confirm_BlankWorkingDirectory_FallsBackToUserProfile_NeverToNull()
    {
        // A null working directory would have PtySession/ConPtySession inherit Accel.exe's own
        // current directory (its build output folder) as the child's cwd - not a real project, and
        // not anything the user has ever trusted, which triggers Claude Code's first-run trust prompt
        // and makes a freshly created session look like it never started. A blank field must never
        // reach the spec builder as null.
        string? receivedWorkingDirectory = "not set";
        var viewModel = new CreateSessionDialogViewModel(
            specBuilder: (arguments, workingDirectory) =>
            {
                receivedWorkingDirectory = workingDirectory;
                return FakeSpec();
            },
            sessionStarter: FakeStarter)
        {
            WorkingDirectory = "   ",
        };

        viewModel.ConfirmCommand.Execute(null);

        Assert.Null(viewModel.ErrorMessage);
        Assert.NotNull(viewModel.LastStartedSession);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), receivedWorkingDirectory);
        viewModel.LastStartedSession!.Dispose();
    }

    [Fact]
    public async System.Threading.Tasks.Task Confirm_WorkingDirectory_ActuallyReachesTheRealChildProcess()
    {
        var workingDirectory = Directory.CreateTempSubdirectory("accel-create-session-wd-test-").FullName;
        try
        {
            var viewModel = new CreateSessionDialogViewModel(
                specBuilder: (arguments, wd) => new PtyLaunchSpec
                {
                    ExecutablePath = CmdPath(),
                    Arguments = arguments,
                    WorkingDirectory = wd,
                },
                sessionStarter: FakeStarter,
                initialWorkingDirectory: workingDirectory);

            viewModel.ConfirmCommand.Execute(null);
            var session = viewModel.LastStartedSession!;
            try
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes("cd\r");
                session.Write(bytes);

                var accumulated = new System.Text.StringBuilder();
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (!accumulated.ToString().Contains(workingDirectory, StringComparison.OrdinalIgnoreCase) && DateTime.UtcNow < deadline)
                {
                    if (session.Output.TryRead(out var chunk))
                    {
                        accumulated.Append(chunk);
                    }
                    else
                    {
                        await System.Threading.Tasks.Task.Delay(25);
                    }
                }

                Assert.Contains(workingDirectory, accumulated.ToString(), StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                session.Dispose();
            }
        }
        finally
        {
            Directory.Delete(workingDirectory, recursive: true);
        }
    }

    private static ModelCatalog WithAndWithoutEffort() => Catalog(
        new ModelCatalogEntry("claude-opus-5-6", "Opus 5.6", null, new[] { "low", "high" }),
        new ModelCatalogEntry("claude-haiku-4-5", "Haiku 4.5", null, Array.Empty<string>()));

    private static ModelCatalog Catalog(params ModelCatalogEntry[] entries) =>
        new((IReadOnlyList<ModelCatalogEntry>)entries, ModelCatalogSource.Discovered);

    private sealed class FakeFolderPicker : Accel.App.Services.IFolderPickerService
    {
        private readonly string? _result;

        public FakeFolderPicker(string? result) => _result = result;

        public string? PickFolder(string description) => _result;
    }
}
