using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using SprintScore.Voting;

namespace SprintScore.Tests;

public class VotingSessionTests
{
    private readonly FakeTimeProvider _time = new();

    private VotingSession NewSession() => new(_time, NullLogger<VotingSession>.Instance);

    [Fact]
    public void Reveal_LogsFinalStatisticsOncePerRound()
    {
        _time.SetUtcNow(new DateTimeOffset(2026, 11, 21, 12, 34, 56, TimeSpan.Zero));
        var logger = new RecordingLogger();
        var session = new VotingSession(_time, logger);
        session.Apply("Vote", 1, "participant", 7);
        session.Apply("Reveal", 1, "admin", 8);
        session.Reveal();
        session.Restart();
        session.Apply("Reveal", 2, "admin");

        Assert.Equal(2, logger.Messages.Count);
        Assert.Contains("2026-11-21 12:34:56 +00:00", logger.Messages[0]);
        Assert.Contains("Проголосовало: 2. Средняя оценка: 7.5", logger.Messages[0]);
        Assert.Contains("Проголосовало: 0. Средняя оценка отсутствует", logger.Messages[1]);
    }

    private sealed class RecordingLogger : ILogger<VotingSession>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level == LogLevel.Information;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(level)) Messages.Add(formatter(state, error));
        }
    }

    /// <summary>Подключает участника с одной вкладкой и сразу отдаёт его id.</summary>
    private static string Join(VotingSession session, string name, bool isAdmin = false)
    {
        session.Connect(name, name + "-conn", isAdmin);
        return name;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    [InlineData(-3)]
    public void Vote_OutsideScale_IsRejected(int score)
    {
        var session = NewSession();
        var alice = Join(session, "alice");

        Assert.False(session.Vote(alice, score));
        Assert.Equal(0, session.Snapshot().VotedCount);
    }

    [Fact]
    public void Vote_Twice_OverwritesWithoutDoubleCounting()
    {
        var session = NewSession();
        var alice = Join(session, "alice");

        session.Vote(alice, 3);
        session.Vote(alice, 9);
        session.Reveal();

        var state = session.Snapshot();
        Assert.Equal(1, state.VotedCount);
        Assert.Equal(9d, state.Average);
        Assert.Equal(1, state.Distribution![8]);
        Assert.Equal(0, state.Distribution[2]);
    }

    [Fact]
    public void RetractVote_ReleasesTheVote()
    {
        var session = NewSession();
        var alice = Join(session, "alice");

        session.Vote(alice, 7);
        Assert.Equal(1, session.Snapshot().VotedCount);

        Assert.True(session.RetractVote(alice));
        Assert.Equal(0, session.Snapshot().VotedCount);
    }

    [Fact]
    public void AfterReveal_VoteAndRetractAreIgnored()
    {
        var session = NewSession();
        var alice = Join(session, "alice");
        var bob = Join(session, "bob");

        session.Vote(alice, 5);
        session.Reveal();

        Assert.False(session.Vote(bob, 10));
        Assert.False(session.Vote(alice, 1));
        Assert.False(session.RetractVote(alice));

        var state = session.Snapshot();
        Assert.Equal(1, state.VotedCount);
        Assert.Equal(5d, state.Average);
    }

    [Fact]
    public void TwoTabsOfSameParticipant_CountAsOne()
    {
        var session = NewSession();
        session.Connect("alice", "tab-1", isAdmin: false);
        session.Connect("alice", "tab-2", isAdmin: false);

        Assert.Equal(1, session.Snapshot().OnlineCount);

        session.Disconnect("tab-1");
        Assert.Equal(1, session.Snapshot().OnlineCount);
    }

    [Fact]
    public void Reconnect_RestoresOwnVote()
    {
        var session = NewSession();
        session.Connect("alice", "tab-1", isAdmin: false);
        session.Vote("alice", 6);
        session.Disconnect("tab-1");

        var self = session.Connect("alice", "tab-2", isAdmin: false);

        Assert.Equal(6, self.MyVote);
        Assert.Equal(1, session.Snapshot().VotedCount);
    }

    [Fact]
    public void Admin_IsCountedOnceAcrossConnections()
    {
        var session = NewSession();
        Join(session, "alice");
        Join(session, "host", isAdmin: true);
        session.Connect("host", "host-second", isAdmin: true);

        Assert.Equal(2, session.Snapshot().OnlineCount);
        session.Disconnect("host-conn");
        Assert.Equal(2, session.Snapshot().OnlineCount);
        session.Disconnect("host-second");
        Assert.Equal(1, session.Snapshot().OnlineCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SwitchingToAdmin_CountsOnePerson(bool disconnectFirst)
    {
        var session = NewSession();
        session.Connect("alice", "participant-tab", false);
        if (disconnectFirst) session.Disconnect("participant-tab");
        session.Connect("alice", "admin-tab", true);

        var state = session.Snapshot();
        Assert.Equal((1, 0, 1), (state.OnlineCount, state.VotedCount, state.TotalCount));
        if (!disconnectFirst) session.Disconnect("participant-tab");
        _time.Advance(TimeSpan.FromMinutes(1));
        session.SweepDepartures();
        state = session.Snapshot();
        Assert.Equal((1, 0, 1), (state.OnlineCount, state.VotedCount, state.TotalCount));
    }

    [Fact]
    public void SwitchingToAdmin_UpdatesExistingVote()
    {
        var session = NewSession();
        session.Connect("alice", "participant-tab", false);
        session.Apply("Vote", 1, "alice", 3);
        var self = session.Connect("alice", "admin-tab", true);
        Assert.Equal(3, self.MyVote);
        session.Apply("Reveal", 1, "alice", 8);
        var state = session.Snapshot();
        Assert.Equal(1, state.VotedCount);
        Assert.Equal(1, state.TotalCount);
        Assert.Equal(8d, state.Average);
    }

    [Fact]
    public void AdminVote_UpdatesCountsResultsAndResets()
    {
        var session = NewSession();
        Join(session, "host", isAdmin: true);
        session.Vote(Join(session, "alice"), 6);
        Assert.Equal("accepted", session.Apply("SetAdminVote", 1, "host", 10));
        Assert.Equal("invalid", session.Apply("SetAdminVote", 1, "host", 11));
        Assert.Equal(2, session.Snapshot().OnlineCount);
        Assert.Equal(2, session.Snapshot().VotedCount);
        Assert.Null(session.Snapshot().Average);
        session.Reveal();
        Assert.Equal(8, session.Snapshot().Average);
        Assert.Equal(1, session.Snapshot().Distribution![9]);
        Assert.Equal("closed", session.Apply("SetAdminVote", 1, "host", null));
        session.Restart();
        Assert.Equal(0, session.Snapshot().VotedCount);
    }

    [Fact]
    public void AdminVote_CanBeClearedBeforeReveal()
    {
        var session = NewSession();
        Join(session, "host", isAdmin: true);
        session.Apply("SetAdminVote", 1, "host", 3);
        Assert.Equal("accepted", session.Apply("SetAdminVote", 1, "host", null));
        Assert.Equal(0, session.Snapshot().VotedCount);
        session.Reveal();
        Assert.Null(session.Snapshot().Average);
    }

    [Fact]
    public void ResultsAreHiddenUntilReveal()
    {
        var session = NewSession();
        var alice = Join(session, "alice");
        session.Vote(alice, 8);

        var before = session.Snapshot();
        Assert.False(before.Revealed);
        Assert.Null(before.Average);
        Assert.Null(before.Distribution);

        session.Reveal();

        var after = session.Snapshot();
        Assert.True(after.Revealed);
        Assert.Equal(8d, after.Average);
        Assert.NotNull(after.Distribution);
    }

    [Fact]
    public void Average_MatchesTheReferenceScreenshot()
    {
        // Восемь голосов со средним 8.25, как на образце: 7, 8×4, 9×3.
        var session = NewSession();
        var scores = new[] { 7, 8, 8, 8, 8, 9, 9, 9 };

        for (var i = 0; i < scores.Length; i++)
        {
            var participant = Join(session, "p" + i);
            session.Vote(participant, scores[i]);
        }

        session.Reveal();
        var state = session.Snapshot();

        Assert.Equal(8, state.VotedCount);
        Assert.Equal(8.25d, state.Average);
        Assert.Equal(1, state.Distribution![6]);  // оценка 7
        Assert.Equal(4, state.Distribution[7]);   // оценка 8
        Assert.Equal(3, state.Distribution[8]);   // оценка 9
        Assert.Equal(0, state.Distribution[9]);   // оценка 10
    }

    [Fact]
    public void Average_IsRoundedToTwoDecimals()
    {
        // 8 + 9 + 9 = 26 / 3 = 8.666… → 8.67
        var session = NewSession();
        var scores = new[] { 8, 9, 9 };

        for (var i = 0; i < scores.Length; i++)
        {
            session.Vote(Join(session, "p" + i), scores[i]);
        }

        session.Reveal();
        Assert.Equal(8.67d, session.Snapshot().Average);
    }

    [Fact]
    public void Average_IsNullWhenNobodyVoted()
    {
        var session = NewSession();
        Join(session, "alice");
        session.Reveal();

        var state = session.Snapshot();
        Assert.Null(state.Average);
        Assert.Equal(new int[10], state.Distribution);
    }

    [Fact]
    public void Restart_ClearsVotesAndOpensNewRound()
    {
        var session = NewSession();
        var alice = Join(session, "alice");
        session.Vote(alice, 4);
        session.Reveal();

        var round = session.Snapshot().Round;
        session.Restart();

        var state = session.Snapshot();
        Assert.False(state.Revealed);
        Assert.Equal(0, state.VotedCount);
        Assert.Null(state.Average);
        Assert.Equal(round + 1, state.Round);
        Assert.True(session.Vote(alice, 4));
    }

    [Theory]
    [InlineData(19, true)]
    [InlineData(20, false)]
    [InlineData(21, false)]
    public void Expiry_DoesNotRequireTimerTick(int seconds, bool retained)
    {
        var returning = NewSession();
        var closing = NewSession();
        foreach (var session in new[] { returning, closing })
        {
            session.Vote(Join(session, "alice"), 9);
            session.Disconnect("alice-conn");
        }
        _time.Advance(TimeSpan.FromSeconds(seconds));

        Assert.Equal(retained ? (int?)9 : null, returning.Connect("alice", "new", false).MyVote);
        closing.Apply("Reveal", 1, "host", 5);
        Assert.Equal(retained ? 7d : 5d, closing.Snapshot().Average);
    }

    [Fact]
    public void Departure_IsIgnoredUntilGraceExpires()
    {
        var session = NewSession();
        var alice = Join(session, "alice");
        session.Vote(alice, 5);
        session.Disconnect("alice-conn");

        // Голос сохраняется на время отсрочки, но участник уже не онлайн.
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.False(session.SweepDepartures());

        var state = session.Snapshot();
        Assert.Equal(0, state.OnlineCount);
        Assert.Equal(1, state.TotalCount);
        Assert.Equal(1, state.VotedCount);
    }

    [Fact]
    public void Departure_RemovesParticipantAndVoteAfterGrace()
    {
        var session = NewSession();
        var alice = Join(session, "alice");
        Join(session, "bob");
        session.Vote(alice, 5);
        session.Disconnect("alice-conn");

        _time.Advance(TimeSpan.FromSeconds(21));
        Assert.True(session.SweepDepartures());

        var state = session.Snapshot();
        Assert.Equal(1, state.OnlineCount);
        Assert.Equal(0, state.VotedCount);
    }

    [Fact]
    public void Reconnect_WithinGrace_KeepsParticipant()
    {
        var session = NewSession();
        var alice = Join(session, "alice");
        session.Vote(alice, 5);
        session.Disconnect("alice-conn");

        _time.Advance(TimeSpan.FromSeconds(5));
        session.Connect(alice, "alice-conn-2", isAdmin: false);
        _time.Advance(TimeSpan.FromSeconds(30));

        Assert.False(session.SweepDepartures());
        Assert.Equal(1, session.Snapshot().VotedCount);
    }

    [Fact]
    public void Sweep_DoesNotTouchRevealedResults()
    {
        var session = NewSession();
        var alice = Join(session, "alice");
        session.Vote(alice, 9);
        session.Reveal();
        session.Disconnect("alice-conn");

        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.True(session.SweepDepartures());

        var state = session.Snapshot();
        Assert.Equal(0, state.OnlineCount);
        Assert.Equal(1, state.TotalCount);
        Assert.Equal(1, state.VotedCount);
        Assert.Equal(9d, state.Average);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NonVoter_LeavesOnlineImmediately_EvenAfterReveal(bool revealFirst)
    {
        var session = NewSession();
        Join(session, "alice");
        Join(session, "bob");
        if (revealFirst) session.Reveal();
        session.Disconnect("alice-conn");
        var immediately = session.Snapshot();
        Assert.Equal((1, 0, 1), (immediately.OnlineCount, immediately.VotedCount, immediately.TotalCount));
        if (!revealFirst) session.Reveal();
        _time.Advance(TimeSpan.FromSeconds(25));
        Assert.True(session.SweepDepartures());
        Assert.Equal(1, session.Snapshot().TotalCount);
        Assert.Equal(0, session.Snapshot().VotedCount);
    }

    [Fact]
    public void Restart_DoesNotKeepDisconnectedParticipantOnline()
    {
        var session = NewSession();
        Join(session, "alice");
        session.Disconnect("alice-conn");
        session.Restart();
        Assert.Equal(0, session.Snapshot().OnlineCount);
        _time.Advance(TimeSpan.FromSeconds(25));
        Assert.True(session.SweepDepartures());
        Assert.Equal(0, session.Snapshot().TotalCount);
    }
    [Theory]
    [InlineData("Vote", 8)]
    [InlineData("RetractVote", null)]
    [InlineData("SetAdminVote", 8)]
    [InlineData("Reveal", 8)]
    [InlineData("Restart", null)]
    public void StaleCommands_DoNotChangeNewRound(string action, int? score)
    {
        var session = NewSession();
        session.Restart();
        Join(session, "alice");
        Assert.Equal("accepted", session.Apply("Vote", 2, "alice", 5));

        Assert.Equal("stale", session.Apply(action, 1, "alice", score));

        var state = session.Snapshot();
        Assert.Equal(2, state.Round);
        Assert.False(state.Revealed);
        Assert.Equal(1, state.VotedCount);
        Assert.Equal(5, session.Connect("alice", "second-tab", false).MyVote);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(10)]
    public void Reveal_UsesFinalAdminVoteAndClosesRound(int? score)
    {
        var session = NewSession();
        session.Apply("SetAdminVote", 1, "host", 2);
        Assert.Equal("accepted", session.Apply("Reveal", 1, "host", score));
        Assert.True(session.Snapshot().Revealed);
        Assert.Equal(score.HasValue ? 1 : 0, session.Snapshot().VotedCount);
        Assert.Equal(score.HasValue ? (double?)score.Value : null, session.Snapshot().Average);
        Assert.Equal("closed", session.Apply("SetAdminVote", 1, "host", 4));
    }

    [Fact]
    public void PersonalUpdates_ContainOnlyOwnersVote()
    {
        var session = NewSession();
        session.Connect("alice", "a1", false);
        session.Connect("alice", "a2", false);
        session.Connect("bob", "b", false);
        session.Connect("host", "h", true);
        session.Vote("alice", 8);
        session.Apply("SetAdminVote", 1, "host", 3);
        var updates = session.Updates();
        Assert.Equal(new[] { "a1", "a2", "b", "h" }, updates.Select(x => x.Connection).Order(StringComparer.Ordinal));
        foreach (var (connection, update) in updates)
        {
            using var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(update));
            var vote = json.RootElement.GetProperty("self").GetProperty("MyVote");
            if (connection.StartsWith("a")) Assert.Equal(8, vote.GetInt32());
            else if (connection == "h") Assert.Equal(3, vote.GetInt32());
            else Assert.Equal(System.Text.Json.JsonValueKind.Null, vote.ValueKind);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, json.RootElement.GetProperty("state").GetProperty("Distribution").ValueKind);
        }
    }
}
