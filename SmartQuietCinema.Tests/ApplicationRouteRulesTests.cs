using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.ApplicationRoutingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>Exercises which applications are offered for redirection, which are selected in advance, and when a consent is still valid.</summary>
public sealed class ApplicationRouteRulesTests
{
    /// <summary>Windows normally plays on the output of processing, which is the ordinary case.</summary>
    private static readonly string[] Ordinary = [SpeakerId];
    private static readonly AudioOutputDevice Speaker = new(SpeakerId, "Speakers (MIDDLETON)", IsRouteTarget: true);
    private static readonly AudioOutputDevice Headset = new(HeadsetId, "Headset", IsRouteTarget: true);

    /// <summary>An uninitialized or failed answer must never look like the default output. Prevents that a failed query leads to overwriting a user setting.</summary>
    /// <param name="state">An unconfirmed state.</param>
    [Theory]
    [InlineData(ApplicationPreferenceState.Unknown)]
    [InlineData(ApplicationPreferenceState.AccessDenied)]
    [InlineData(ApplicationPreferenceState.Unsupported)]
    [InlineData(ApplicationPreferenceState.NotAnswering)]
    [InlineData(ApplicationPreferenceState.ProcessEnded)]
    public void UnconfirmedAnswerMatchesNoAssignment(ApplicationPreferenceState state)
    {
        ApplicationPreference answer = ApplicationPreference.Unconfirmed(state);

        Assert.Equal(ApplicationPreferenceState.Unknown, default);
        Assert.False(answer.IsConfirmed);
        Assert.False(answer.FollowsDefault);
        Assert.False(answer.IsAssignment(null));
        Assert.False(answer.IsAssignment(SpeakerId));
    }

    /// <summary>An empty endpoint and a confirmed state without an endpoint are programming errors. Prevents that an adapter turns an empty answer into an output.</summary>
    [Fact]
    public void InconsistentPreferencesAreRefused()
    {
        Assert.Throws<ArgumentException>(() => ApplicationPreference.ForEndpoint(" "));
        Assert.Throws<ArgumentOutOfRangeException>(() => ApplicationPreference.Unconfirmed(ApplicationPreferenceState.Default));
    }

    /// <summary>Only an active own output outside the processed device bypasses processing. Prevents a dialog about applications that are processed anyway.</summary>
    [Fact]
    public void OnlyActiveOwnOutputsAreOffered()
    {
        using var fixture = new ApplicationRoutingFixture();
        foreach (string name in new[] { "default", "virtual", "missing", "own" }) fixture.Applications.Start(name);
        fixture.Applications.Choose("virtual", VirtualId.ToUpperInvariant());
        fixture.Applications.Choose("own", SpeakerId);
        foreach (RoutedRenderRole role in Enum.GetValues<RoutedRenderRole>()) fixture.Applications.Answers[(ManualApplications.Identity("missing"), role)] = ApplicationPreference.ForEndpoint(HeadsetId, isActive: false);

        ApplicationRouteSurvey survey = fixture.Survey();

        Assert.Equal("own", Assert.Single(survey.Routes).DisplayName);
        Assert.Empty(survey.Unreadable);
        Assert.Equal(0, fixture.Applications.OpenHandles);
    }

    /// <summary>
    /// If one role cannot be read, the application is reported as unreadable, although the other role is known. Prevents both a partial redirection and the
    /// false statement that the application is unaffected.
    /// </summary>
    /// <param name="state">Why the role cannot be read.</param>
    [Theory]
    [InlineData(ApplicationPreferenceState.Unknown)]
    [InlineData(ApplicationPreferenceState.AccessDenied)]
    [InlineData(ApplicationPreferenceState.Unsupported)]
    public void UnreadableApplicationIsNeitherOfferedNorIgnored(ApplicationPreferenceState state)
    {
        using var fixture = new ApplicationRoutingFixture();
        fixture.Applications.Start("player");
        fixture.Applications.Choose("player", SpeakerId);
        fixture.Applications.Answers[(ManualApplications.Identity("player"), RoutedRenderRole.Console)] = ApplicationPreference.Unconfirmed(state);

        ApplicationRouteSurvey survey = fixture.Survey();

        Assert.Empty(survey.Routes);
        Assert.Equal("player", Assert.Single(survey.Unreadable).DisplayName);
    }

    /// <summary>
    /// Several processes of one file are one entry, a process that just ended does not hide the others, and the signs of a conversation of every process
    /// count. Prevents duplicate entries for a browser and a call that is overlooked because another process records.
    /// </summary>
    [Fact]
    public void ProcessesOfOneApplicationAreCombined()
    {
        using var fixture = new ApplicationRoutingFixture();
        fixture.Applications.Start("browser").HasEnded = true;
        fixture.Applications.Start("browser");
        fixture.Applications.Start("browser", communication: CommunicationEvidence.Recording);
        fixture.Applications.Choose("browser", SpeakerId);

        ApplicationRoute route = Assert.Single(fixture.Survey().Routes);

        Assert.Equal(CommunicationEvidence.Recording, route.Communication);
    }

    /// <summary>
    /// Six processes of an application do not answer, as observed with a real one, and the seventh names the own output. The application is offered once.
    /// Prevents that the first process decides and the application is called unreadable.
    /// </summary>
    [Fact]
    public void OneAnswerIsEnoughAmongSilentHelpers()
    {
        using var fixture = new ApplicationRoutingFixture();
        for (int i = 0; i < 6; i++) fixture.Applications.StartHelper("player").Sessions = [new(SpeakerId, IsActive: false)];
        fixture.Applications.Start("player").Sessions = [new(SpeakerId, IsActive: true)];
        fixture.Applications.Choose("player", SpeakerId);

        ApplicationRouteSurvey survey = fixture.Survey();

        Assert.Equal(SpeakerId, Assert.Single(survey.Routes).GroupEndpointId);
        Assert.Empty(survey.Unreadable);
        Assert.False(survey.IsRetryUseful);
    }

    /// <summary>
    /// The process that plays does not answer, or no process does. The application is unreadable, and another look soon is useful, which then succeeds. Prevents that
    /// the answer of a helper or the missing answer after a start is taken for the output of the playing process.
    /// </summary>
    /// <param name="hasOtherAnswer">Whether a silent process of the same application answers.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlayingProcessWithoutAnAnswerIsAskedAgain(bool hasOtherAnswer)
    {
        using var fixture = new ApplicationRoutingFixture();
        ManualApplications.Process player = fixture.Applications.StartHelper("player");
        player.Sessions = [new(SpeakerId, IsActive: true)];
        if (hasOtherAnswer) fixture.Applications.Start("player");
        fixture.Applications.Choose("player", SpeakerId);

        ApplicationRouteSurvey before = fixture.Survey();
        player.Answer = null;
        ApplicationRouteSurvey after = fixture.Survey();

        Assert.Empty(before.Routes);
        Assert.Single(before.Unreadable);
        Assert.True(before.IsRetryUseful);
        Assert.Single(after.Routes);
        Assert.False(after.IsRetryUseful);
    }

    /// <summary>Two processes of one application name different outputs. Nothing is offered, because one of them must be wrong. Prevents a change on a doubtful basis.</summary>
    [Fact]
    public void ContradictoryProcessesAreUnreadable()
    {
        using var fixture = new ApplicationRoutingFixture();
        fixture.Applications.Start("player");
        fixture.Applications.Start("player").Answer = ApplicationPreference.ForEndpoint(HeadsetId);
        fixture.Applications.Choose("player", SpeakerId);

        ApplicationRouteSurvey survey = fixture.Survey();

        Assert.Empty(survey.Routes);
        Assert.Equal("player", Assert.Single(survey.Unreadable).DisplayName);
        Assert.False(survey.IsRetryUseful);
    }

    /// <summary>
    /// The explicit assignment to the device that is the default output as well is an own output, although both sound the same. Prevents that an application is
    /// overlooked that would bypass processing as soon as the default output changes.
    /// </summary>
    [Fact]
    public void OwnOutputEqualToTheDefaultOutputCounts()
    {
        using var fixture = new ApplicationRoutingFixture();
        foreach (string name in new[] { "explicit", "default" }) fixture.Applications.Start(name);
        fixture.Endpoints.Current = new(SpeakerId, SpeakerId, SpeakerId);
        fixture.Applications.Choose("explicit", SpeakerId);

        Assert.Equal("explicit", Assert.Single(fixture.Survey().Routes).DisplayName);
    }

    /// <summary>
    /// Names do not identify an application: two programs with one name stay separate, and two processes of one program with different names stay together.
    /// Prevents the double entries of the Windows volume mixer and a merge of unrelated programs.
    /// </summary>
    [Fact]
    public void NamesDoNotIdentifyApplications()
    {
        using var fixture = new ApplicationRoutingFixture();
        fixture.Applications.Start("first");
        fixture.Applications.Start("second");
        fixture.Applications.Processes[0] = fixture.Applications.Processes[0] with { Name = "Music" };
        fixture.Applications.Processes[1] = fixture.Applications.Processes[1] with { Name = "Music" };
        fixture.Applications.Processes.Add(fixture.Applications.Processes[0] with { Name = "Music and Podcasts", Sessions = [new(HeadsetId, IsActive: false)] });
        foreach (string name in new[] { "first", "second" }) fixture.Applications.Choose(name, SpeakerId);

        IReadOnlyList<ApplicationRoute> routes = fixture.Survey().Routes;

        Assert.Equal([ManualApplications.Identity("first"), ManualApplications.Identity("second")], routes.Select(route => route.Identity));
        Assert.All(routes, route => Assert.Equal("Music", route.DisplayName));
    }

    /// <summary>
    /// During processing, an application with the default output counts as playing outside only while every active session is on another device. The inactive
    /// session that Windows keeps after a change does not count, and neither does the moment with two active ones. Prevents a false hint after every change.
    /// </summary>
    /// <param name="speakerActive">Whether the session on the speaker is active.</param>
    /// <param name="virtualActive">Whether the session on the virtual endpoint is active.</param>
    /// <param name="isOutside">Whether the application plays outside of processing.</param>
    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    public void OnlyActiveSessionsShowWhereAnApplicationPlays(bool speakerActive, bool virtualActive, bool isOutside)
    {
        using var fixture = new ApplicationRoutingFixture();
        foreach (string name in new[] { "player", "own" }) fixture.Applications.Start(name).Sessions = [new(SpeakerId, speakerActive), new(VirtualId, virtualActive)];
        fixture.Applications.Choose("own", SpeakerId);

        IReadOnlyList<ApplicationIdentity> outside = ApplicationRouteRules.FindOutside(fixture.Applications.FindApplications(), VirtualId);

        Assert.Equal(isOutside ? [ManualApplications.Identity("player")] : [], outside);
    }

    /// <summary>
    /// The decision of the owner: only an application that is heard on the output of processing already is selected in advance. Everything doubtful and every
    /// sign of a conversation needs a click. Prevents that private sound appears on another device without an action of the user.
    /// </summary>
    [Fact]
    public void OnlyUnambiguousApplicationsOnTheSameOutputArePreselected()
    {
        Assert.True(Preselected(Route("player", SpeakerId, SpeakerId)));
        Assert.True(Preselected(Route("player", SpeakerId, SpeakerId.ToUpperInvariant())));
        Assert.False(Preselected(Route("discord", HeadsetId, HeadsetId)));
        Assert.False(Preselected(Route("player", HeadsetId, SpeakerId)));
        Assert.False(Preselected(Route("player", null, SpeakerId)));
        Assert.False(Preselected(Route("player", SpeakerId, null)));
        foreach (CommunicationEvidence sign in new[] { CommunicationEvidence.Recording, CommunicationEvidence.RecordingAssignment, CommunicationEvidence.CommunicationsAssignment, CommunicationEvidence.Unknown })
            Assert.False(Preselected(Route("player", SpeakerId, SpeakerId, sign)), sign.ToString());
    }

    /// <summary>The checkbox of an output has three states that follow its applications. Prevents that a partial selection looks complete or empty.</summary>
    [Fact]
    public void OutputCheckboxHasThreeStates()
    {
        ApplicationRoute first = Route("a", SpeakerId, SpeakerId), second = Route("b", SpeakerId, SpeakerId), other = Route("c", HeadsetId, HeadsetId);
        var selection = new ApplicationRouteSelection([second, other, first], Speaker, Ordinary);
        ApplicationRouteGroup group = selection.Groups.Single(group => group.EndpointId == SpeakerId);

        Assert.Equal([first, second], group.Routes);
        Assert.True(selection.GetState(group));
        selection.Select(first, false);
        Assert.Null(selection.GetState(group));
        selection.Select(second, false);
        Assert.False(selection.GetState(group));
        selection.Select(first, true);
        selection.Select(second, true);
        Assert.True(selection.GetState(group));
        Assert.False(selection.IsSelected(other));
        Assert.Throws<ArgumentException>(() => selection.Select(Route("unlisted", SpeakerId, SpeakerId), true));
    }

    /// <summary>Removing every application is a decision, not a cancellation. Prevents that processing cannot be enabled without redirecting something.</summary>
    [Fact]
    public void EmptySelectionIsConfirmed()
    {
        ApplicationRoute route = Route("player", SpeakerId, SpeakerId);
        var selection = new ApplicationRouteSelection([route], Speaker, Ordinary);
        selection.Select(route, false);

        ConfirmedApplicationSelection? confirmed = selection.Confirm();

        Assert.NotNull(confirmed);
        Assert.Empty(confirmed.Selected);
        Assert.Equal(route, Assert.Single(confirmed.Offered));
    }

    /// <summary>
    /// Every fact that can bring the sound of an application to people who did not hear it before is a separate reason, and they can occur together. Any of them
    /// prevents the automatic selection, also when Windows itself plays on another device, because the application would be heard there while it waits for its
    /// restoration. Prevents a silent exposure and a warning that names the wrong reason.
    /// </summary>
    [Fact]
    public void EveryPrivacyRiskIsNamedAndPreventsThePreselection()
    {
        ApplicationRoute player = Route("player", SpeakerId, SpeakerId);
        Assert.Equal(ApplicationPrivacyRisk.None, Risks(player, SpeakerId));
        Assert.Equal(ApplicationPrivacyRisk.OtherDevice, Risks(Route("player", HeadsetId, HeadsetId), SpeakerId));
        Assert.Equal(ApplicationPrivacyRisk.ConflictingOutputs, Risks(Route("player", null, SpeakerId), SpeakerId));
        Assert.Equal(ApplicationPrivacyRisk.ConflictingOutputs | ApplicationPrivacyRisk.OtherDevice, Risks(Route("player", HeadsetId, SpeakerId), SpeakerId));
        Assert.Equal(ApplicationPrivacyRisk.Communication, Risks(player with { Communication = CommunicationEvidence.Recording }, SpeakerId));
        Assert.Equal(ApplicationPrivacyRisk.OtherDefaultOutput, Risks(player, HeadsetId));
        Assert.Equal(ApplicationPrivacyRisk.OtherDefaultOutput, Risks(player, SpeakerId, HeadsetId));
        Assert.Equal(ApplicationPrivacyRisk.OtherDefaultOutput, Risks(player));
        Assert.False(new ApplicationRouteSelection([player], Speaker, [HeadsetId]).IsSelected(player));
        static ApplicationPrivacyRisk Risks(ApplicationRoute route, params string[] ordinary) => ApplicationRouteRules.FindRisks(route, SpeakerId, ordinary);
    }

    /// <summary>
    /// A selected application whose output cannot be read at this moment stays part of the selection, and one that was not selected is not added. Prevents that
    /// processing starts with fewer applications than the user confirmed without telling it.
    /// </summary>
    [Fact]
    public void UnreadableSelectedApplicationIsNotDropped()
    {
        ApplicationRoute player = Route("player", SpeakerId, SpeakerId);

        ApplicationSelectionReuse reuse = Confirm(player).Reuse(new([], [new(player.Identity, "player"), new(ManualApplications.Identity("other"), "other")]), SpeakerId, Ordinary);

        Assert.False(reuse.IsConsentRequired);
        Assert.Equal(player, Assert.Single(reuse.Routes));
    }

    /// <summary>
    /// A review during processing shows the redirected applications as selected, also those that are never selected in advance, because the user has agreed to
    /// them. Prevents that a click on Apply silently removes them.
    /// </summary>
    [Fact]
    public void ProcessedApplicationIsSelectedInAReview()
    {
        ApplicationRoute chat = Route("chat", HeadsetId, HeadsetId, CommunicationEvidence.Recording);

        Assert.True(new ApplicationRouteSelection([chat], Speaker, Ordinary, processed: [chat.Identity]).IsSelected(chat));
    }

    /// <summary>
    /// The next dialog of the same run repeats the choice for the same output. A selected application is not carried over to another output, another own output
    /// or a conversation. Prevents that an earlier consent reaches another device.
    /// </summary>
    [Fact]
    public void PreviousChoiceIsRepeatedOnlyWhereItWasGiven()
    {
        ApplicationRoute chat = Route("chat", HeadsetId, HeadsetId), player = Route("player", SpeakerId, SpeakerId);
        var first = new ApplicationRouteSelection([chat, player], Speaker, Ordinary);
        first.Select(chat, true);
        first.Select(player, false);
        ConfirmedApplicationSelection previous = first.Confirm();

        var same = new ApplicationRouteSelection([chat, player], Speaker, Ordinary, previous);
        Assert.True(same.IsSelected(chat));
        Assert.False(same.IsSelected(player));

        AudioOutputDevice monitor = new("monitor", "Monitor", IsRouteTarget: true);
        Assert.False(new ApplicationRouteSelection([chat], monitor, Ordinary, previous).IsSelected(chat));
        Assert.False(IsSelectedAgain(chat with { ConsoleEndpointId = "monitor", MultimediaEndpointId = "monitor" }));
        Assert.False(IsSelectedAgain(chat with { Communication = CommunicationEvidence.Recording }));
        Assert.False(IsSelectedAgain(chat with { Evidence = new("stamp-2", "other publisher", "chat") }));
        bool IsSelectedAgain(ApplicationRoute route) => new ApplicationRouteSelection([route], Speaker, Ordinary, previous).IsSelected(route);
    }

    /// <summary>
    /// An application that was left out stays left out only in the same situation. After a change by the user, for another output, and for another program at
    /// the same path the normal rules decide again. Prevents that a new program inherits a choice and that a later decision of the user is ignored.
    /// </summary>
    [Fact]
    public void LeftOutApplicationIsJudgedAgainAfterAChange()
    {
        ApplicationRoute player = Route("player", SpeakerId, SpeakerId), moved = Route("player", HeadsetId, HeadsetId);
        var first = new ApplicationRouteSelection([player], Speaker, Ordinary);
        first.Select(player, false);
        ConfirmedApplicationSelection previous = first.Confirm();
        ConfirmedApplicationSelection untouched = new ApplicationRouteSelection([moved], Speaker, Ordinary).Confirm();

        Assert.False(IsSelected(player, Speaker, previous));
        Assert.False(IsSelected(player with { Evidence = new("stamp-2") }, Speaker, previous));
        Assert.True(IsSelected(player with { Evidence = new("stamp-2", "other publisher", "player") }, Speaker, previous));
        Assert.True(IsSelected(player, Speaker, untouched));
        Assert.True(IsSelected(moved, Headset, untouched));
        static bool IsSelected(ApplicationRoute route, AudioOutputDevice output, ConfirmedApplicationSelection previous) => new ApplicationRouteSelection([route], output, [output.Id], previous).IsSelected(route);
    }

    /// <summary>
    /// The user selected an application that is used for conversations. The next dialog lists it, but does not select it, although nothing changed. Prevents that
    /// one consent turns into an automatic selection of private sound.
    /// </summary>
    [Fact]
    public void ConversationIsNeverSelectedInAdvance()
    {
        ApplicationRoute chat = Route("chat", SpeakerId, SpeakerId, CommunicationEvidence.RecordingAssignment);
        var first = new ApplicationRouteSelection([chat], Speaker, Ordinary);
        first.Select(chat, true);

        Assert.False(new ApplicationRouteSelection([chat], Speaker, Ordinary, first.Confirm()).IsSelected(chat));
    }

    /// <summary>After a sleep the same situation needs no second dialog, and applications that appeared meanwhile are not added.</summary>
    [Fact]
    public void UnchangedSelectionIsReusedAfterSleep()
    {
        ApplicationRoute player = Route("player", SpeakerId, SpeakerId), ended = Route("ended", SpeakerId, SpeakerId);

        ApplicationSelectionReuse reuse = Confirm(player, ended).Reuse(Found([player, Route("new", SpeakerId, SpeakerId)]), SpeakerId, Ordinary);

        Assert.False(reuse.IsConsentRequired);
        Assert.Equal(player, Assert.Single(reuse.Routes));
    }

    /// <summary>
    /// Every condition of the owner for the reuse after a sleep, one at a time. Nothing is redirected then, not even an unchanged second application. Prevents
    /// a silent redirection that the consent does not cover.
    /// </summary>
    [Fact]
    public void ChangedSituationAfterSleepNeedsNewConsent()
    {
        ApplicationRoute player = Route("player", SpeakerId, SpeakerId), other = Route("other", SpeakerId, SpeakerId);
        ConfirmedApplicationSelection confirmed = Confirm(player, other);

        AssertConsentRequired(confirmed.Reuse(Found([player, other]), HeadsetId, Ordinary));
        AssertConsentRequired(confirmed.Reuse(Found([player, other]), SpeakerId, [HeadsetId]));
        AssertConsentRequired(confirmed.Reuse(Found([player, other]), SpeakerId, [SpeakerId, HeadsetId]));
        AssertConsentRequired(confirmed.Reuse(Found([player, other]), SpeakerId, []));
        AssertConsentRequired(confirmed.Reuse(Found([player with { MultimediaEndpointId = HeadsetId }, other]), SpeakerId, Ordinary));
        AssertConsentRequired(confirmed.Reuse(Found([player with { ConsoleEndpointId = null }, other]), SpeakerId, Ordinary));
        AssertConsentRequired(confirmed.Reuse(Found([player with { Evidence = new("stamp-2") }, other]), SpeakerId, Ordinary));
        AssertConsentRequired(confirmed.Reuse(Found([player with { Communication = CommunicationEvidence.Recording }, other]), SpeakerId, Ordinary));

        static void AssertConsentRequired(ApplicationSelectionReuse reuse)
        {
            Assert.True(reuse.IsConsentRequired);
            Assert.Empty(reuse.Routes);
        }
    }

    /// <summary>No question appears when no selected application bypasses processing anymore, for example after the user chose the default output. Prevents a needless dialog.</summary>
    [Fact]
    public void NothingToRedirectAfterSleepNeedsNoQuestion()
    {
        ApplicationSelectionReuse reuse = Confirm(Route("player", SpeakerId, SpeakerId)).Reuse(Found([Route("new", SpeakerId, SpeakerId)]), SpeakerId, Ordinary);

        Assert.Equal((0, false), (reuse.Routes.Count, reuse.IsConsentRequired));
    }

    /// <summary>
    /// A signed update keeps the identity, an unsigned change is uncertain, and another publisher is another program. The package name already contains the
    /// publisher. Prevents that an old output is assigned to a foreign program at the same path, without losing every normal update.
    /// </summary>
    [Fact]
    public void EvidenceSeparatesUpdatesFromReplacements()
    {
        ApplicationEvidence signed = new("stamp-1", "publisher", "player"), unsigned = new("stamp-1");
        Assert.Equal(ApplicationMatch.Same, Compare(unsigned, unsigned));
        Assert.Equal(ApplicationMatch.Updated, Compare(signed, signed with { FileStamp = "stamp-2" }));
        Assert.Equal(ApplicationMatch.Uncertain, Compare(unsigned, unsigned with { FileStamp = "stamp-2" }));
        Assert.Equal(ApplicationMatch.Uncertain, Compare(signed, unsigned with { FileStamp = "stamp-2" }));
        Assert.Equal(ApplicationMatch.Uncertain, Compare(signed, signed with { FileStamp = "stamp-2", Product = "other" }));
        Assert.Equal(ApplicationMatch.Uncertain, Compare(signed with { Product = null }, new("stamp-2", "publisher")));
        Assert.Equal(ApplicationMatch.Uncertain, Compare(new(null), new(null)));
        Assert.Equal(ApplicationMatch.Replaced, Compare(signed, signed with { FileStamp = "stamp-2", Publisher = "other" }));
        Assert.Equal(ApplicationMatch.Same, new ApplicationEvidence(null).CompareTo(ApplicationKind.Packaged, new(null)));
        static ApplicationMatch Compare(ApplicationEvidence before, ApplicationEvidence now) => before.CompareTo(ApplicationKind.Desktop, now);
    }

    /// <summary>Paths are compared without case, kinds are separate, and the text form reveals no path. Prevents duplicate entries and user names in logs.</summary>
    [Fact]
    public void IdentityIgnoresCaseAndHidesItsPath()
    {
        ApplicationIdentity identity = new(ApplicationKind.Desktop, @"C:\Users\Somebody\Player.exe");

        Assert.Equal(identity, new(ApplicationKind.Desktop, @"c:\users\somebody\PLAYER.EXE"));
        Assert.Equal(identity.GetHashCode(), new ApplicationIdentity(ApplicationKind.Desktop, @"c:\users\somebody\PLAYER.EXE").GetHashCode());
        Assert.NotEqual(identity, new(ApplicationKind.Packaged, identity.Key));
        Assert.DoesNotContain("Somebody", identity.ToString());
    }

    /// <summary>Creates an application that bypasses processing.</summary>
    private static ApplicationRoute Route(string name, string? console, string? multimedia, CommunicationEvidence communication = CommunicationEvidence.None)
        => new(ManualApplications.Identity(name), new("stamp-1", "publisher", name), name, console, multimedia, communication);

    /// <summary>Creates the result of a look at the running applications without an unreadable one.</summary>
    private static ApplicationRouteSurvey Found(IReadOnlyList<ApplicationRoute> routes) => new(routes, []);

    /// <summary>Checks whether a new dialog selects an application in advance.</summary>
    private static bool Preselected(ApplicationRoute route) => new ApplicationRouteSelection([route], Speaker, Ordinary).IsSelected(route);

    /// <summary>Confirms a dialog in which the given applications are selected.</summary>
    private static ConfirmedApplicationSelection Confirm(params ApplicationRoute[] routes) => new ApplicationRouteSelection(routes, Speaker, Ordinary).Confirm();
}
