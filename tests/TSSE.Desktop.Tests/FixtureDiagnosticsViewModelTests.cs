using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TSSE.Desktop.Services;
using TSSE.Desktop.ViewModels;
using Xunit;

namespace TSSE.Desktop.Tests;

public sealed class FixtureDiagnosticsViewModelTests
{
    [Fact]
    public void SyntheticExamplesDistinguishSyntaxHintAndByteEquality()
    {
        var demo = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("en")));
        Assert.Contains("parsed syntax only", demo.Status, StringComparison.Ordinal);
        Assert.Contains("text prefix", demo.Signature, StringComparison.Ordinal);
        Assert.Contains("yes", demo.RoundTrip, StringComparison.Ordinal);
        demo.Selected = demo.Examples.Single(item => item.Key == "duplicates");
        Assert.Contains("block IDs: 1", demo.Duplicates, StringComparison.Ordinal);
        Assert.Contains("blocks: 1", demo.Duplicates, StringComparison.Ordinal);
        demo.Selected = demo.Examples.Single(item => item.Key == "legacy-info");
        Assert.Contains("55 (compatibility unverified)", demo.LegacyVersion, StringComparison.Ordinal);
        demo.Selected = demo.Examples.Single(item => item.Key == "coaches");
        Assert.Contains("Synthetic historical Coaches preview", demo.CoachSummary, StringComparison.Ordinal);
        Assert.Contains("XP: 4321", demo.CoachSummary, StringComparison.Ordinal);
        Assert.Contains("referenced stops: 1", demo.CoachSummary, StringComparison.Ordinal);
        Assert.Contains("job-log entries: 1", demo.CoachSummary, StringComparison.Ordinal);
        Assert.Contains("bus references: 1", demo.CoachSummary, StringComparison.Ordinal);
        Assert.Contains("current bus-job reference: resolved", demo.CoachSummary, StringComparison.Ordinal);
        Assert.Contains("vehicle modes my/assigned: truck/coach", demo.CoachSummary, StringComparison.Ordinal);
        Assert.Contains("candidate skill ranks: long_duty=2", demo.CoachSummary, StringComparison.Ordinal);
        Assert.Contains("ecodriving=2", demo.CoachSummary, StringComparison.Ordinal);
        demo.Selected = demo.Examples.Single(item => item.Key == "opaque");
        Assert.Contains("unclassified syntax", demo.Status, StringComparison.Ordinal);
        Assert.Contains("Incomplete", demo.Duplicates, StringComparison.Ordinal);
        Assert.Contains("yes", demo.RoundTrip, StringComparison.Ordinal);
        demo.Selected = demo.Examples.Single(item => item.Key == "unclosed");
        Assert.Contains("invalid or incomplete", demo.Status, StringComparison.Ordinal);
        Assert.Contains("UnclosedBlock", demo.Error, StringComparison.Ordinal);
        Assert.Contains("not performed", demo.RoundTrip, StringComparison.Ordinal);
        demo.Selected = demo.Examples.Single(item => item.Key == "unexpected-close");
        Assert.Contains("line 1, column 1", demo.Error, StringComparison.Ordinal);
        demo.Selected = demo.Examples.Single(item => item.Key == "encrypted");
        Assert.Contains("unsupported", demo.Status, StringComparison.Ordinal);
        Assert.Contains("encrypted prefix", demo.Signature, StringComparison.Ordinal);
        Assert.Contains("not performed", demo.RoundTrip, StringComparison.Ordinal);
        demo.Selected = new FixtureDiagnosticsExample("external", "external");
        Assert.Equal("encrypted", demo.Selected.Key);
    }

    [Fact]
    public void GermanLabelsMakeTheSyntheticBoundaryVisible()
    {
        var demo = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("de")));
        Assert.Contains("kein Spielstand", demo.Description, StringComparison.Ordinal);
        demo.Selected = demo.Examples.Single(item => item.Key == "unexpected-close");
        Assert.Contains("Zeile 1, Spalte 1", demo.Error, StringComparison.Ordinal);
        demo.Selected = demo.Examples.Single(item => item.Key == "binary");
        Assert.Contains("BSII-Formatversionshinweis: 2", demo.BinaryHeader, StringComparison.Ordinal);
        Assert.Contains("ungeprüft", demo.BinaryHeader, StringComparison.Ordinal);
        Assert.Contains("nicht verfügbar", demo.Duplicates, StringComparison.Ordinal);
        Assert.Contains("Binärpräfix", demo.Signature, StringComparison.Ordinal);
        Assert.Contains("nicht durchgeführt", demo.RoundTrip, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitFileBytesAreDecodedInMemoryAndNeverReportedAsCompatible()
    {
        var viewModel = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("en")));
        byte[] bytes = "SiiNunit\n{\n demo : sample {\n  unknown: \"kept\"\n }\n}\n"u8.ToArray();

        viewModel.InspectSelectedBytes(bytes);

        Assert.Contains("Decoded text SII payload", viewModel.ImportResult, StringComparison.Ordinal);
        Assert.Contains("2 parsed blocks", viewModel.ImportResult, StringComparison.Ordinal);
        Assert.Contains("not game compatibility", viewModel.ImportResult, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitTextImportDisplaysOnlyUnambiguousKnownProfileValues()
    {
        var viewModel = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("en")));
        byte[] bytes = "SiiNunit\n{\n economy : e {\n  bank: b\n  experience_points: 500\n  extra: \"kept\"\n }\n bank : b {\n  money_account: 987654\n }\n}\n"u8.ToArray();

        viewModel.InspectSelectedBytes(bytes);

        Assert.Contains("balance 987654; XP 500", viewModel.ImportResult, StringComparison.Ordinal);
        Assert.Contains("mapping unverified", viewModel.ImportResult, StringComparison.Ordinal);
        Assert.DoesNotContain("extra", viewModel.ImportResult, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitTextImportLabelsHistoricalCoachFieldsWithoutClaimingDlcSupport()
    {
        var viewModel = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("en")));
        byte[] bytes = "SiiNunit\n{\n economy : e {\n  bus_experience_points: 55\n }\n}\n"u8.ToArray();

        viewModel.InspectSelectedBytes(bytes);

        Assert.Contains("Historical Coaches fields detected", viewModel.ImportResult, StringComparison.Ordinal);
        Assert.Contains("legacy schema only", viewModel.ImportResult, StringComparison.Ordinal);
        Assert.Contains("DLC compatibility unverified", viewModel.ImportResult, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitCoachTextImportCountsOnlyExistingCandidateSkillFields()
    {
        var viewModel = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("en")));
        byte[] bytes = "SiiNunit\n{\n economy : e {\n  bus_experience_points: 55\n  long_duty: 2\n  ecodriving: 3\n }\n}\n"u8.ToArray();

        viewModel.InspectSelectedBytes(bytes);

        Assert.Contains("2 candidate skill fields (long_duty=2, ecodriving=3)", viewModel.ImportResult, StringComparison.Ordinal);
        Assert.Contains("DLC compatibility unverified", viewModel.ImportResult, StringComparison.Ordinal);
    }

    [Fact]
    public void SelectedPlainTextProfileCanOnlyBeEditedInMemoryAndCleared()
    {
        var viewModel = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("en")));
        byte[] bytes = "SiiNunit\n{\n economy : e {\n  bank: b\n  experience_points: 500\n  bus_experience_points: 200\n  long_duty: 1\n  unknown_coach_field: preserve-me\n }\n bank : b {\n  money_account: 987654\n }\n}\n"u8.ToArray();
        byte[] originalHash = SHA256.HashData(bytes);

        viewModel.InspectSelectedBytes(bytes);
        SelectedProfileEditPreviewViewModel preview = viewModel.ProfilePreview;

        Assert.True(preview.HasInspection);
        Assert.True(preview.IsEditable);
        Assert.Equal("987654", preview.BalanceInput);
        Assert.Equal("500", preview.ExperienceInput);
        Assert.Equal("200", preview.CoachExperienceInput);
        CoachSkillEditPreviewViewModel skill = Assert.Single(preview.CoachSkills);
        Assert.Equal("long_duty", skill.FieldName);
        Assert.True(skill.IsEditable);

        preview.BalanceInput = "-2000";
        preview.ActionCommand.Execute("balance");
        skill.ValueInput = "3";
        skill.ActionCommand.Execute("apply");

        Assert.True(preview.IsDirty);
        Assert.Contains("money_account: 987654 → -2000", preview.ChangeSummary, StringComparison.Ordinal);
        Assert.Contains("long_duty: 1 → 3", preview.ChangeSummary, StringComparison.Ordinal);
        Assert.Equal(originalHash, SHA256.HashData(bytes));

        preview.ActionCommand.Execute("undo");
        preview.ActionCommand.Execute("undo");
        Assert.False(preview.IsDirty);
        Assert.Equal("987654", preview.BalanceInput);
        Assert.Equal("1", skill.ValueInput);

        preview.ActionCommand.Execute("clear");
        Assert.False(preview.HasInspection);
        Assert.False(preview.IsEditable);
        Assert.Empty(preview.CoachSkills);
        Assert.Equal(string.Empty, preview.BalanceInput);
    }

    [Fact]
    public void SelectedCoachSkillOutsideLegacyPreviewBoundIsVisibleButNotEditable()
    {
        var viewModel = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("en")));
        byte[] bytes = "SiiNunit\n{\n economy : e {\n  bank: b\n  experience_points: 500\n  long_duty: 4\n }\n bank : b {\n  money_account: 9\n }\n}\n"u8.ToArray();

        viewModel.InspectSelectedBytes(bytes);

        CoachSkillEditPreviewViewModel skill = Assert.Single(viewModel.ProfilePreview.CoachSkills);
        Assert.False(skill.IsEditable);
        Assert.Contains("outside the legacy preview bound", skill.Status, StringComparison.Ordinal);
        Assert.False(viewModel.ProfilePreview.IsDirty);
    }

    [Fact]
    public void SelectedProfileCareerSkillsAreEditedOnlyInMemoryAndUndoable()
    {
        var viewModel = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("en")));
        byte[] bytes = "SiiNunit\n{\n economy : e {\n  bank: b\n  experience_points: 500\n  adr: 5\n  long_dist: 2\n  unknown_field: keep-me\n }\n bank : b {\n  money_account: 987654\n }\n}\n"u8.ToArray();
        byte[] originalHash = SHA256.HashData(bytes);

        viewModel.InspectSelectedBytes(bytes);
        SelectedProfileEditPreviewViewModel preview = viewModel.ProfilePreview;

        Assert.True(preview.HasCareerSkills);
        Assert.Equal(2, preview.CareerSkills.Count);
        ProfileSkillEditPreviewViewModel adr = Assert.Single(preview.CareerSkills, item => item.FieldName == "adr");
        ProfileSkillEditPreviewViewModel longDistance = Assert.Single(preview.CareerSkills, item => item.FieldName == "long_dist");
        Assert.True(adr.IsEditable);
        Assert.True(longDistance.IsEditable);

        longDistance.ValueInput = "6";
        longDistance.ActionCommand.Execute("apply");
        Assert.True(preview.IsDirty);
        Assert.Contains("long_dist: 2 → 6", preview.ChangeSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("unknown_field", preview.ChangeSummary, StringComparison.Ordinal);
        Assert.Equal(originalHash, SHA256.HashData(bytes));

        preview.ActionCommand.Execute("undo");
        Assert.False(preview.IsDirty);
        Assert.Equal("2", longDistance.ValueInput);
        preview.ActionCommand.Execute("redo");
        Assert.True(preview.IsDirty);
        Assert.Equal("6", longDistance.ValueInput);

        preview.ActionCommand.Execute("clear");
        Assert.Empty(preview.CareerSkills);
        Assert.False(preview.HasCareerSkills);
    }

    [Fact]
    public void SelectedProfileCareerSkillOutsideHistoricalBoundIsVisibleButNotEditable()
    {
        var viewModel = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("en")));
        byte[] bytes = "SiiNunit\n{\n economy : e {\n  bank: b\n  experience_points: 500\n  long_dist: 7\n }\n bank : b {\n  money_account: 9\n }\n}\n"u8.ToArray();

        viewModel.InspectSelectedBytes(bytes);

        ProfileSkillEditPreviewViewModel skill = Assert.Single(viewModel.ProfilePreview.CareerSkills);
        Assert.False(skill.IsEditable);
        Assert.Contains("outside the historical bound", skill.ValueInput, StringComparison.Ordinal);
        Assert.Contains("Not editable", skill.Status, StringComparison.Ordinal);
        Assert.False(viewModel.ProfilePreview.IsDirty);
    }

    [Fact]
    public void UserSuppliedScsCCopyIsNeverOpenedForEditing()
    {
        string? sourcePath = Environment.GetEnvironmentVariable("TSSE_REAL_SAVE_COPY_PATH");
        if (string.IsNullOrWhiteSpace(sourcePath))
            Assert.Skip("Set TSSE_REAL_SAVE_COPY_PATH to an explicitly approved ScsC save copy to verify the authentication edit gate.");

        byte[] source = File.ReadAllBytes(sourcePath);
        byte[] sourceHash = SHA256.HashData(source);
        try
        {
            var viewModel = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("en")));

            viewModel.InspectSelectedBytes(source);

            Assert.True(viewModel.ProfilePreview.HasInspection);
            Assert.False(viewModel.ProfilePreview.IsEditable);
            Assert.Contains("ScsC authentication is unverified", viewModel.ProfilePreview.Status, StringComparison.Ordinal);
            Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(sourcePath)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(source);
            CryptographicOperations.ZeroMemory(sourceHash);
        }
    }

    [Fact]
    public void UserSuppliedTextCoachCopyOpensOnlyAnInMemoryProfilePreview()
    {
        string? sourcePath = Environment.GetEnvironmentVariable("TSSE_REAL_COACH_TEXT_COPY_PATH");
        if (string.IsNullOrWhiteSpace(sourcePath))
            Assert.Skip("Set TSSE_REAL_COACH_TEXT_COPY_PATH to an explicitly approved plain-text save copy to run this read-only-source UI smoke test.");

        byte[] source = File.ReadAllBytes(sourcePath);
        byte[] sourceHash = SHA256.HashData(source);
        var viewModel = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("en")));
        try
        {
            viewModel.InspectSelectedBytes(source);

            Assert.True(viewModel.ProfilePreview.HasInspection);
            Assert.True(viewModel.ProfilePreview.IsEditable);
            Assert.Contains("unique legacy-shaped text profile was loaded", viewModel.ProfilePreview.Status, StringComparison.Ordinal);
            Assert.NotEmpty(viewModel.ProfilePreview.CoachSkills);
            Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(sourcePath)));

            viewModel.ProfilePreview.Clear();
            Assert.False(viewModel.ProfilePreview.IsEditable);
            Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(sourcePath)));
        }
        finally
        {
            viewModel.ProfilePreview.Clear();
            CryptographicOperations.ZeroMemory(source);
            CryptographicOperations.ZeroMemory(sourceHash);
        }
    }

    [Fact]
    public void ExplicitBinaryImportShowsCandidateCoachSkillTypeCodeWithoutInterpretingItsValue()
    {
        var viewModel = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("en")));

        viewModel.InspectSelectedBytes(BinaryCoachSkillFixture());

        Assert.Contains("Raw BSII type codes for candidate skill fields (values uninterpreted): long_duty=0x00000025", viewModel.ImportResult, StringComparison.Ordinal);
        Assert.Contains("DLC compatibility unverified", viewModel.ImportResult, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidSelectedBytesReturnControlledFailure()
    {
        var viewModel = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("de")));

        viewModel.InspectSelectedBytes("not a save"u8);

        Assert.Contains("nicht unterstützte oder ungültige Nutzdaten", viewModel.ImportResult, StringComparison.Ordinal);
        Assert.Contains("keine Daten geändert", viewModel.ImportResult, StringComparison.Ordinal);
    }

    [Fact]
    public void UnsupportedSelectedBinaryVersionReturnsControlledFailure()
    {
        var viewModel = new FixtureDiagnosticsViewModel(new UiTextCatalog(CultureInfo.GetCultureInfo("de")));

        viewModel.InspectSelectedBytes("BSII\u0009\u0000\u0000\u0000"u8);

        Assert.Contains("nicht unterstützte oder ungültige Nutzdaten", viewModel.ImportResult, StringComparison.Ordinal);
        Assert.Contains("keine Daten geändert", viewModel.ImportResult, StringComparison.Ordinal);
    }

    private static byte[] BinaryCoachSkillFixture()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        static void Name(BinaryWriter output, string value)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(value);
            output.Write((uint)bytes.Length);
            output.Write(bytes);
        }
        writer.Write("BSII"u8);
        writer.Write(3u);
        writer.Write(0u); writer.Write((byte)1); writer.Write(1u); Name(writer, "economy");
        writer.Write(0x25u); Name(writer, "bus_experience_points");
        writer.Write(0x25u); Name(writer, "long_duty");
        writer.Write(0u);
        writer.Write(1u); writer.Write((byte)0xff); writer.Write(7ul);
        writer.Write(55); writer.Write(2);
        writer.Write(0u); writer.Write((byte)0);
        return stream.ToArray();
    }
}
