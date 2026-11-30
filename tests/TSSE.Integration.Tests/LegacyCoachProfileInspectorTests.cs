using System.Security.Cryptography;
using TSSE.GameAdapters.Editing;
using TSSE.Savegames.Syntax;
using Xunit;

namespace TSSE.Integration.Tests;

public sealed class LegacyCoachProfileInspectorTests
{
    [Fact]
    public void ReadsOnlyHistoricallyModeledCoachMetricsAndResolvesExistingReferences()
    {
        SiiSyntaxDocument document = SiiSyntaxDocument.Parse(Fixture);
        string unchanged = document.ToText();

        var result = new LegacyCoachProfileInspector(document, "economy-id").Snapshot;

        Assert.Equal(4321, result.Counters["bus_experience_points"]);
        Assert.Equal(-17, result.Counters["bus_total_distance"]);
        Assert.Null(result.Counters["bus_game_time"]);
        Assert.Equal(new[] { "stop-a" }, result.StopIds);
        Assert.Equal("log-id", result.JobLogId);
        Assert.Equal(2, result.JobLogVersion);
        Assert.Equal(1, result.JobLogEntryCount);
        Assert.Equal(new LegacyCoachStopSnapshot("stop-a", true, 1), Assert.Single(result.Stops));
        Assert.Null(result.Player);
        Assert.Equal(unchanged, document.ToText());
    }

    [Fact]
    public void MissingCoachFieldsAreReportedAsAbsentWithoutInventingDefaults()
    {
        const string input = "SiiNunit\n{\n economy : e {\n }\n}\n";
        var result = new LegacyCoachProfileInspector(SiiSyntaxDocument.Parse(input), "e").Snapshot;

        Assert.All(result.Counters.Values, Assert.Null);
        Assert.Empty(result.StopIds);
        Assert.Null(result.JobLogId);
        Assert.All(result.CoachSkills.Values, Assert.Null);
    }

    [Fact]
    public void ReadsPresentCandidateCoachSkillValuesWithoutAssumingUnverifiedRankLimit()
    {
        string input = Fixture.Replace("bus_experience_points: 4321", "bus_experience_points: 4321\n  long_duty: 2\n  ecodriving: 3", StringComparison.Ordinal);
        LegacyCoachEconomySnapshot snapshot = new LegacyCoachProfileInspector(SiiSyntaxDocument.Parse(input), "economy-id").Snapshot;

        Assert.Equal(2, snapshot.CoachSkills["long_duty"]);
        Assert.Equal(3, snapshot.CoachSkills["ecodriving"]);
        Assert.Null(snapshot.CoachSkills["tight_schedule"]);
        string beyondCandidateLimit = input.Replace("long_duty: 2", "long_duty: 4", StringComparison.Ordinal);
        LegacyCoachEconomySnapshot unclassified = new LegacyCoachProfileInspector(
            SiiSyntaxDocument.Parse(beyondCandidateLimit), "economy-id").Snapshot;
        Assert.Equal(4, unclassified.CoachSkills["long_duty"]);
    }

    [Fact]
    public void UserSuppliedTextCopyInspectsObservedCoachProfileFieldsWithoutChangingSource()
    {
        string? sourcePath = Environment.GetEnvironmentVariable("TSSE_REAL_COACH_TEXT_COPY_PATH");
        if (string.IsNullOrWhiteSpace(sourcePath))
            Assert.Skip("Set TSSE_REAL_COACH_TEXT_COPY_PATH to an explicitly approved text save copy to run this read-only-source smoke test.");

        byte[] sourceBytes = File.ReadAllBytes(sourcePath);
        byte[] sourceHash = SHA256.HashData(sourceBytes);
        try
        {
            SiiEncodedText encoded = SiiEncodedText.Parse(sourceBytes);
            Assert.Equal(sourceBytes, encoded.ToBytes());
            SiiBlock[] economyBlocks = encoded.Syntax.Blocks.Where(block => block.Type == "economy").ToArray();
            Assert.True(economyBlocks.Length == 1, "The supplied text copy must contain exactly one economy block.");
            Assert.False(string.IsNullOrWhiteSpace(economyBlocks[0].Id));

            LegacyCoachEconomySnapshot snapshot = new LegacyCoachProfileInspector(
                encoded.Syntax, economyBlocks[0].Id!).Snapshot;
            Assert.True(snapshot.CoachSkills.Values.Any(value => value.HasValue),
                "The supplied text copy should contain at least one observed candidate Coaches skill field.");
            Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(sourcePath)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sourceBytes);
            CryptographicOperations.ZeroMemory(sourceHash);
        }
    }

    [Theory]
    [InlineData("bus_stops: 2\n  bus_stops[0]: stop-a")]
    [InlineData("bus_stops: 1\n  bus_stops[1]: stop-a")]
    [InlineData("bus_stops: 0\n  bus_stops[x]: stop-a")]
    public void IncompleteOrMalformedArraysFailClosed(string fields)
    {
        string input = "SiiNunit\n{\n economy : e {\n  " + fields + "\n }\n}\n";

        Assert.Throws<InvalidOperationException>(() => new LegacyCoachProfileInspector(SiiSyntaxDocument.Parse(input), "e"));
    }

    [Fact]
    public void DanglingReferencesAndMalformedMetricsFailClosed()
    {
        string dangling = Fixture.Replace("bus_stop : stop-a", "other : stop-a", StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => new LegacyCoachProfileInspector(SiiSyntaxDocument.Parse(dangling), "economy-id"));

        string malformed = Fixture.Replace("bus_experience_points: 4321", "bus_experience_points: 2147483648", StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => new LegacyCoachProfileInspector(SiiSyntaxDocument.Parse(malformed), "economy-id"));
    }

    [Fact]
    public void PlayerBusAndActiveJobReferencesAreReportedWithoutAssumingTheirBlockSchemas()
    {
        string input = Fixture.Replace("bus_job_log: log-id", "bus_job_log: log-id\n  player: player-a", StringComparison.Ordinal)
            .Replace(" bus_job_log : log-id {", " player : player-a {\n  my_vehicles_mode: truck\n  assigned_vehicles_mode: coach\n  buses: 2\n  buses[0]: bus-a\n  buses[1]: bus-missing\n  current_bus_job: job-a\n }\n vehicle : bus-a {\n  unknown_bus_field: retained\n }\n bus_job : job-a {\n  unknown_job_field: retained\n }\n bus_job_log : log-id {", StringComparison.Ordinal);

        LegacyCoachPlayerSnapshot player = new LegacyCoachProfileInspector(SiiSyntaxDocument.Parse(input), "economy-id").Snapshot.Player!;

        Assert.Equal(LegacyCoachReferenceState.Resolved, player.Buses[0].State);
        Assert.Equal("vehicle", player.Buses[0].ResolvedType);
        Assert.Equal(LegacyCoachReferenceState.Unresolved, player.Buses[1].State);
        Assert.Equal(LegacyCoachReferenceState.Resolved, player.CurrentBusJob!.State);
        Assert.Equal("bus_job", player.CurrentBusJob.ResolvedType);

        string ambiguous = input.Replace(" bus_job : job-a {", " future_unit : bus-a {\n }\n bus_job : job-a {", StringComparison.Ordinal);
        LegacyCoachUnitReference bus = new LegacyCoachProfileInspector(SiiSyntaxDocument.Parse(ambiguous), "economy-id")
            .Snapshot.Player!.Buses[0];
        Assert.Equal(LegacyCoachReferenceState.Ambiguous, bus.State);
        Assert.Null(bus.ResolvedType);
    }

    private const string Fixture = "SiiNunit\n{\n economy : economy-id {\n  bus_experience_points: 4321\n  bus_total_distance: -17\n  bus_stops: 1\n  bus_stops[0]: stop-a\n  bus_job_log: log-id\n }\n bus_stop : stop-a {\n  discovered: true\n  lines_offer: 1\n  lines_offer[0]: line-a\n }\n bus_job_log : log-id {\n  version: 2\n  entries: 1\n  entries[0]: entry-a\n }\n}\n";
}
