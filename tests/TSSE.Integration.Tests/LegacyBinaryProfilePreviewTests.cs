using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using TSSE.Core.Editing;
using TSSE.GameAdapters.Editing;
using TSSE.Savegames.Diagnostics;
using TSSE.Savegames.Syntax;
using Xunit;

namespace TSSE.Integration.Tests;

public sealed class LegacyBinaryProfilePreviewTests
{
    private static readonly byte[] ScsKey =
    [
        0x2a, 0x5f, 0xcb, 0x17, 0x91, 0xd2, 0x2f, 0xb6,
        0x02, 0x45, 0xb3, 0xd8, 0x36, 0x9e, 0xd0, 0xb2,
        0xc2, 0x73, 0x71, 0x56, 0x3f, 0xbf, 0x1f, 0x3c,
        0x9e, 0xdf, 0x6b, 0x11, 0x82, 0x5a, 0x5d, 0x0a
    ];

    [Fact]
    public void ReadOnlyInspectorReadsKnownSyntheticBinaryProfileValues()
    {
        byte[] payload = BinaryProfileFixture();

        ProfileValues values = LegacyProfileReadInspector.InspectBinary(payload);

        Assert.Equal(new ProfileValues(123456789, 42, 7), values);
    }

    [Fact]
    public void BinaryCoachCounterInspectorReadsOnlySourceObservedInt32Fields()
    {
        byte[] payload = BinaryProfileFixture();
        IReadOnlyDictionary<string, long?> counters = LegacyCoachProfileInspector.InspectBinaryCounters(
            ExperimentalBinarySiiReader.Read(payload));

        Assert.Equal(7L, counters["bus_experience_points"]);
        Assert.Null(counters["bus_total_distance"]);
        Assert.Equal(8, counters.Count);
    }

    [Fact]
    public void BinaryCandidateCoachSkillInspectionReportsOnlyRawFieldTypeCodes()
    {
        IReadOnlyList<ExperimentalBinaryBlock> blocks = ExperimentalBinarySiiReader.Read(BinaryProfileFixture(includeCoachSkill: true));

        IReadOnlyDictionary<string, uint?> types = LegacyCoachProfileInspector.InspectBinaryCandidateSkillTypeCodes(blocks);

        Assert.Equal(0x25u, types["long_duty"]);
        Assert.Null(types["tight_schedule"]);
        Assert.Equal(6, types.Count);
    }

    [Fact]
    public void EditsSyntheticBinaryProfileScalarsAsOneUndoableChangeAndRetainsUnknownBytes()
    {
        byte[] original = BinaryProfileFixture();
        ExperimentalBinaryBlock economy = Assert.Single(
            ExperimentalBinarySiiReader.Read(original), block => block.Type == "economy");
        var preview = new LegacyBinaryProfilePreview(original, economy.Identifier!);

        Assert.Equal(new ProfileValues(123456789, 42, 7), preview.Current);
        preview.Apply(new ProfileValues(-987654321, uint.MaxValue - 1, int.MinValue));

        Assert.Equal(new ProfileValues(-987654321, uint.MaxValue - 1, int.MinValue), preview.Current);
        Assert.Equal(3, preview.Changes.Count);
        Assert.True(preview.IsDirty);
        IReadOnlyList<ExperimentalBinaryBlock> parsed = ExperimentalBinarySiiReader.Read(preview.PreviewBytes);
        Assert.Equal("preserve bank unknown field", Assert.Single(parsed, block => block.Type == "bank").StringFields["mod_blob"]);
        Assert.Equal("preserve economy unknown field", Assert.Single(parsed, block => block.Type == "economy").StringFields["mod_blob"]);

        Assert.True(preview.Undo());
        Assert.False(preview.IsDirty);
        Assert.Equal(original, preview.PreviewBytes);
        Assert.True(preview.Redo());
        Assert.Equal(new ProfileValues(-987654321, uint.MaxValue - 1, int.MinValue), preview.Current);
    }

    [Fact]
    public void SupportsObservedUnsignedBinaryCoachExperienceWithoutWideningOrChangingItsType()
    {
        byte[] original = BinaryProfileFixture(coachExperienceTypeCode: 0x27);
        var preview = CreatePreview(original);

        Assert.Equal(7L, preview.Current.CoachExperience);
        Assert.Equal(7L, LegacyProfileReadInspector.InspectBinary(original).CoachExperience);
        Assert.Equal(7L, LegacyCoachProfileInspector.InspectBinaryCounters(
            ExperimentalBinarySiiReader.Read(original))["bus_experience_points"]);

        long maximumNonNil = (long)uint.MaxValue - 1;
        preview.Apply(preview.Current with { CoachExperience = maximumNonNil });

        Assert.Equal(maximumNonNil, preview.Current.CoachExperience);
        Assert.Equal(0x27u, Assert.Single(ExperimentalBinarySiiReader.Read(preview.PreviewBytes), block => block.Type == "economy")
            .RawFields["bus_experience_points"].TypeCode);
        Assert.True(preview.Undo());
        Assert.Equal(original, preview.PreviewBytes);
        Assert.True(preview.Redo());
        Assert.Equal(maximumNonNil, preview.Current.CoachExperience);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            preview.Apply(preview.Current with { CoachExperience = uint.MaxValue }));
    }

    [Fact]
    public void EditsOnlyPresentObservedUnsignedCoachSkillFieldsAndResetsAsOneHistoryEntry()
    {
        var preview = CreatePreview(BinaryProfileFixture(includeCoachSkill: true, coachSkillTypeCode: 0x27));

        Assert.Equal((byte)2, preview.CoachSkills["long_duty"]);
        Assert.Single(preview.CoachSkills);
        Assert.Throws<InvalidOperationException>(() => preview.SetCoachSkill("tight_schedule", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => preview.SetCoachSkill("long_duty", 4));
        Assert.Equal((byte)2, preview.CoachSkills["long_duty"]);

        preview.SetCoachSkill("long_duty", 3);
        preview.ResetCoachSkills();

        Assert.Equal((byte)0, preview.CoachSkills["long_duty"]);
        Assert.Single(preview.Changes);
        Assert.True(preview.Undo());
        Assert.Equal((byte)3, preview.CoachSkills["long_duty"]);
        Assert.True(preview.Undo());
        Assert.Equal((byte)2, preview.CoachSkills["long_duty"]);
    }

    [Theory]
    [InlineData(0x25u)]
    [InlineData(0x27u)]
    public void EditsPresentLegacyCareerSkillsWithoutChangingTheirObservedBinaryTypes(uint fieldType)
    {
        byte[] original = BinaryProfileFixture(includeCareerSkills: true, careerSkillTypeCode: fieldType);
        var preview = CreatePreview(original);

        Assert.Equal(6, preview.CareerSkills.Count);
        Assert.Equal((byte)5, preview.CareerSkills["adr"]);
        Assert.Equal((byte)2, preview.CareerSkills["long_dist"]);
        Assert.Throws<ArgumentException>(() => preview.SetCareerSkill("not_a_skill", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => preview.SetCareerSkill("long_dist", 7));

        preview.SetCareerSkill("adr", 63);
        preview.SetCareerSkill("long_dist", 6);
        IReadOnlyList<ExperimentalBinaryBlock> changedBlocks = ExperimentalBinarySiiReader.Read(preview.PreviewBytes);
        ExperimentalBinaryBlock changedEconomy = Assert.Single(changedBlocks, block => block.Type == "economy");
        Assert.Equal(fieldType, changedEconomy.RawFields["adr"].TypeCode);
        Assert.Equal(fieldType, changedEconomy.RawFields["long_dist"].TypeCode);
        Assert.Equal((byte)63, preview.CareerSkills["adr"]);
        Assert.Equal((byte)6, preview.CareerSkills["long_dist"]);

        preview.ResetCareerSkills();
        Assert.All(preview.CareerSkills.Values, value => Assert.Equal((byte)0, value));
        Assert.True(preview.Undo());
        Assert.Equal((byte)63, preview.CareerSkills["adr"]);
        Assert.Equal((byte)6, preview.CareerSkills["long_dist"]);
        Assert.True(preview.Undo());
        Assert.Equal((byte)2, preview.CareerSkills["long_dist"]);
        Assert.True(preview.Undo());
        Assert.Equal(original, preview.PreviewBytes);
        Assert.True(preview.Redo());
        Assert.True(preview.Redo());
        Assert.True(preview.Redo());
        Assert.All(preview.CareerSkills.Values, value => Assert.Equal((byte)0, value));
    }

    [Fact]
    public void RefusesToCreateMissingCareerSkillFieldsAndRejectsOutOfRangeExistingValues()
    {
        var withoutSkills = CreatePreview(BinaryProfileFixture());
        Assert.Empty(withoutSkills.CareerSkills);
        Assert.Throws<InvalidOperationException>(() => withoutSkills.SetCareerSkill("adr", 1));

        var invalidRank = CreatePreview(BinaryProfileFixture(includeCareerSkills: true, careerSkillValue: 7));
        Assert.Throws<InvalidOperationException>(() => _ = invalidRank.CareerSkills);
    }

    [Fact]
    public void RefusesToCreateMissingCoachFieldAndRejectsLegacyNilExperience()
    {
        var withoutCoach = CreatePreview(BinaryProfileFixture(includeCoachExperience: false));
        byte[] before = withoutCoach.PreviewBytes;

        Assert.Null(withoutCoach.Current.CoachExperience);
        Assert.Throws<InvalidOperationException>(() =>
            withoutCoach.Apply(new ProfileValues(1, 2, 3)));
        Assert.Equal(before, withoutCoach.PreviewBytes);
        Assert.Empty(withoutCoach.Changes);

        byte[] nilExperience = BinaryProfileFixture(experience: uint.MaxValue);
        ExperimentalBinaryBlock economy = Assert.Single(
            ExperimentalBinarySiiReader.Read(nilExperience), block => block.Type == "economy");
        Assert.Throws<InvalidOperationException>(() =>
            new LegacyBinaryProfilePreview(nilExperience, economy.Identifier!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportsNewRawBsiiCopyFromBinaryOrScsCSourceWithoutChangingSource(bool scsCWrapped)
    {
        byte[] payload = BinaryProfileFixture(includeCoachSkill: true, coachSkillTypeCode: 0x27, includeCareerSkills: true);
        byte[] sourceBytes = scsCWrapped ? EncryptScsC(payload) : payload;
        string directory = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(directory, "source.sii");
            string destinationPath = Path.Combine(directory, "edited-copy.bsii-diagnostic");
            File.WriteAllBytes(sourcePath, sourceBytes);
            byte[] originalHash = SHA256.HashData(File.ReadAllBytes(sourcePath));
            LegacyBinaryProfilePreview preview = CreatePreview(payload);
            preview.Apply(new ProfileValues(-987654321, 1234, 9));
            preview.SetCoachSkill("long_duty", 3);
            preview.SetCareerSkill("adr", 63);
            preview.SetCareerSkill("long_dist", 6);
            byte[] expectedOutput = preview.PreviewBytes;

            LegacyBinaryProfileCopyResult result = LegacyBinaryProfileCopyWriter.WriteNewRawBsiiCopy(
                sourcePath, destinationPath, payload, expectedOutput);

            Assert.Equal(LegacyBinaryProfileCopyStatus.Success, result.Status);
            Assert.Equal(expectedOutput.Length, result.BytesWritten!.Value);
            Assert.Equal(scsCWrapped, result.SourceContainerAuthenticationUnverified);
            Assert.False(result.GameLoadCompatibilityVerified);
            Assert.Equal(originalHash, SHA256.HashData(File.ReadAllBytes(sourcePath)));

            byte[] outputBytes = File.ReadAllBytes(destinationPath);
            Assert.Equal("BSII"u8.ToArray(), outputBytes[..4]);
            Assert.Equal(expectedOutput, outputBytes);
            using SiiDecodedSave output = SiiSaveContainerDecoder.Decode(outputBytes);
            Assert.Equal(SiiPayloadFormat.Binary, output.Format);
            Assert.False(output.ContainerAuthenticationUnverified);
            Assert.Equal(expectedOutput, output.Payload.ToArray());

            IReadOnlyList<ExperimentalBinaryBlock> blocks = ExperimentalBinarySiiReader.Read(output.Payload.Span);
            Assert.Equal("preserve bank unknown field", Assert.Single(blocks, block => block.Type == "bank").StringFields["mod_blob"]);
            Assert.Equal("preserve economy unknown field", Assert.Single(blocks, block => block.Type == "economy").StringFields["mod_blob"]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportsEditedBinaryProfileAsValidatedTextCopyWithoutChangingSource(bool scsCWrapped)
    {
        byte[] payload = BinaryProfileFixture(includeCoachSkill: true, coachSkillTypeCode: 0x27, includeCareerSkills: true);
        byte[] sourceBytes = scsCWrapped ? EncryptScsC(payload) : payload;
        string directory = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(directory, "source.sii");
            string destinationPath = Path.Combine(directory, "edited-copy.sii");
            File.WriteAllBytes(sourcePath, sourceBytes);
            byte[] originalHash = SHA256.HashData(File.ReadAllBytes(sourcePath));

            LegacyBinaryProfilePreview preview = CreatePreview(payload);
            preview.Apply(new ProfileValues(-987654321, 1234, 9));
            preview.SetCoachSkill("long_duty", 3);
            preview.SetCareerSkill("adr", 63);
            preview.SetCareerSkill("long_dist", 6);
            byte[] expectedBinary = preview.PreviewBytes;

            LegacyBinaryTextSaveCopyResult result = LegacyBinaryTextSaveCopyWriter.WriteNewCopy(
                sourcePath, destinationPath, payload, expectedBinary);

            Assert.Equal(LegacyBinaryTextSaveCopyStatus.Success, result.Status);
            Assert.Equal(scsCWrapped, result.SourceContainerAuthenticationUnverified);
            Assert.False(result.GameLoadCompatibilityVerified);
            Assert.Equal(originalHash, SHA256.HashData(File.ReadAllBytes(sourcePath)));

            byte[] outputBytes = File.ReadAllBytes(destinationPath);
            SiiEncodedText output = SiiEncodedText.Parse(outputBytes);
            Assert.Empty(output.Syntax.OpaqueLines);
            Assert.Equal("SiiNunit", output.Syntax.Blocks[0].Type);
            SiiBlock bank = Assert.Single(output.Syntax.Blocks, block => block.Type == "bank");
            SiiBlock economy = Assert.Single(output.Syntax.Blocks, block => block.Type == "economy");
            Assert.Equal("-987654321", Assert.Single(bank.Fields, field => field.Name == "money_account").Value);
            Assert.Equal("1234", Assert.Single(economy.Fields, field => field.Name == "experience_points").Value);
            Assert.Equal("9", Assert.Single(economy.Fields, field => field.Name == "bus_experience_points").Value);
            Assert.Equal("3", Assert.Single(economy.Fields, field => field.Name == "long_duty").Value);
            Assert.Equal("63", Assert.Single(economy.Fields, field => field.Name == "adr").Value);
            Assert.Equal("6", Assert.Single(economy.Fields, field => field.Name == "long_dist").Value);
            Assert.Equal("\"preserve bank unknown field\"", Assert.Single(bank.Fields, field => field.Name == "mod_blob").Value);
            Assert.Equal("\"preserve economy unknown field\"", Assert.Single(economy.Fields, field => field.Name == "mod_blob").Value);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BinaryToTextCopyWriterDoesNotCreateAnOutputForUnchangedOrMismatchedSource()
    {
        byte[] original = BinaryProfileFixture();
        string directory = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(directory, "source.sii");
            string destinationPath = Path.Combine(directory, "edited-copy.sii");
            File.WriteAllBytes(sourcePath, original);

            LegacyBinaryTextSaveCopyResult unchanged = LegacyBinaryTextSaveCopyWriter.WriteNewCopy(
                sourcePath, destinationPath, original, original);
            Assert.Equal(LegacyBinaryTextSaveCopyStatus.NoChanges, unchanged.Status);
            Assert.False(File.Exists(destinationPath));

            LegacyBinaryProfilePreview preview = CreatePreview(original);
            preview.Apply(preview.Current with { Balance = 99 });
            LegacyBinaryTextSaveCopyResult mismatch = LegacyBinaryTextSaveCopyWriter.WriteNewCopy(
                sourcePath, destinationPath, BinaryProfileFixture(experience: 43), preview.PreviewBytes);
            Assert.Equal(LegacyBinaryTextSaveCopyStatus.PreviewSourceMismatch, mismatch.Status);
            Assert.False(File.Exists(destinationPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BinaryToTextCopyWriterNeverOverwritesAnExistingDestination()
    {
        byte[] payload = BinaryProfileFixture();
        LegacyBinaryProfilePreview preview = CreatePreview(payload);
        preview.Apply(preview.Current with { Balance = 99 });
        string directory = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(directory, "source.sii");
            string destinationPath = Path.Combine(directory, "existing-copy.sii");
            byte[] existing = "preserve this file"u8.ToArray();
            File.WriteAllBytes(sourcePath, payload);
            File.WriteAllBytes(destinationPath, existing);

            LegacyBinaryTextSaveCopyResult result = LegacyBinaryTextSaveCopyWriter.WriteNewCopy(
                sourcePath, destinationPath, payload, preview.PreviewBytes);

            Assert.Equal(LegacyBinaryTextSaveCopyStatus.DestinationAlreadyExists, result.Status);
            Assert.Equal(existing, File.ReadAllBytes(destinationPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BinaryToTextCopyWriterRejectsUnknownFieldChanges()
    {
        byte[] payload = BinaryProfileFixture();
        byte[] edited = (byte[])payload.Clone();
        ExperimentalBinaryBlock bank = Assert.Single(ExperimentalBinarySiiReader.Read(payload), block => block.Type == "bank");
        ExperimentalBinaryRawField unknown = bank.RawFields["mod_blob"];
        edited[unknown.ByteOffset + sizeof(uint)] ^= 1;

        string directory = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(directory, "source.sii");
            string destinationPath = Path.Combine(directory, "edited-copy.sii");
            File.WriteAllBytes(sourcePath, payload);

            LegacyBinaryTextSaveCopyResult result = LegacyBinaryTextSaveCopyWriter.WriteNewCopy(
                sourcePath, destinationPath, payload, edited);

            Assert.Equal(LegacyBinaryTextSaveCopyStatus.CandidateRejected, result.Status);
            Assert.Equal(LegacyBinaryProfileCopyStatus.UnapprovedFieldChanged, result.BinaryRejection);
            Assert.False(File.Exists(destinationPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BinaryToTextCopyWriterRejectsDiagnosticOrOtherOutputExtensions()
    {
        byte[] payload = BinaryProfileFixture();
        LegacyBinaryProfilePreview preview = CreatePreview(payload);
        preview.Apply(preview.Current with { Balance = 99 });
        string directory = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(directory, "source.sii");
            string destinationPath = Path.Combine(directory, "edited-copy.bsii-diagnostic");
            File.WriteAllBytes(sourcePath, payload);

            LegacyBinaryTextSaveCopyResult result = LegacyBinaryTextSaveCopyWriter.WriteNewCopy(
                sourcePath, destinationPath, payload, preview.PreviewBytes);

            Assert.Equal(LegacyBinaryTextSaveCopyStatus.UnsafeDestinationExtension, result.Status);
            Assert.False(File.Exists(destinationPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RealScsCCopyProducesOnlyATemporaryTextCandidateWhenExplicitlyConfigured()
    {
        string? sourcePath = Environment.GetEnvironmentVariable("TSSE_REAL_SAVE_COPY_PATH");
        if (string.IsNullOrWhiteSpace(sourcePath))
            Assert.Skip("Set TSSE_REAL_SAVE_COPY_PATH to an explicitly approved save copy to run this read-only-source smoke test.");

        byte[] sourceBytes = File.ReadAllBytes(sourcePath);
        byte[] sourceHash = SHA256.HashData(sourceBytes);
        byte[]? payload = null;
        byte[]? candidate = null;
        byte[]? outputBytes = null;
        string? directory = null;
        bool preserveOutput = !string.IsNullOrWhiteSpace(
            Environment.GetEnvironmentVariable("TSSE_REAL_SAVE_COPY_OUTPUT_PATH"));
        try
        {
            using (SiiDecodedSave decoded = SiiSaveContainerDecoder.Decode(sourceBytes))
            {
                Assert.Equal(SiiPayloadFormat.Binary, decoded.Format);
                Assert.True(decoded.ContainerAuthenticationUnverified);
                ReadOnlyMemory<byte> snapshot = decoded.Payload;
                try { payload = snapshot.ToArray(); }
                finally
                {
                    if (MemoryMarshal.TryGetArray(snapshot, out ArraySegment<byte> segment) && segment.Array is not null)
                        CryptographicOperations.ZeroMemory(segment.AsSpan());
                }
            }

            ExperimentalBinaryBlock economy = Assert.Single(
                ExperimentalBinarySiiReader.Read(payload!), block => block.Type == "economy");
            var preview = new LegacyBinaryProfilePreview(payload!, economy.Identifier!);
            ProfileValues current = preview.Current;
            long balance = current.Balance == long.MaxValue ? current.Balance - 1 : current.Balance + 1;
            uint experience = current.Experience == uint.MaxValue - 1 ? current.Experience - 1 : current.Experience + 1;
            preview.Apply(current with { Balance = balance, Experience = experience });

            byte[] valuesPreview = preview.PreviewBytes;
            IReadOnlyDictionary<string, byte> careerSkills = preview.CareerSkills;
            Assert.NotEmpty(careerSkills);
            string[] editedCareerSkills = careerSkills.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray();
            foreach (string name in editedCareerSkills)
            {
                byte rank = careerSkills[name];
                byte maximum = LegacyProfileSkillCatalog.MaximumRank(name);
                preview.SetCareerSkill(name, rank == maximum ? (byte)(rank - 1) : (byte)(rank + 1));
            }

            byte[] careerPreview = preview.PreviewBytes;
            bool careerUndoRedoMatches = true;
            for (int index = 0; index < editedCareerSkills.Length; index++)
                careerUndoRedoMatches &= preview.Undo();
            careerUndoRedoMatches &= valuesPreview.AsSpan().SequenceEqual(preview.PreviewBytes);
            for (int index = 0; index < editedCareerSkills.Length; index++)
                careerUndoRedoMatches &= preview.Redo();
            careerUndoRedoMatches &= careerPreview.AsSpan().SequenceEqual(preview.PreviewBytes);
            CryptographicOperations.ZeroMemory(valuesPreview);
            CryptographicOperations.ZeroMemory(careerPreview);

            IReadOnlyDictionary<string, byte> skills = preview.CoachSkills;
            string? skill = skills.Keys.OrderBy(name => name, StringComparer.Ordinal).FirstOrDefault();
            if (skill is not null)
            {
                byte rank = skills[skill];
                preview.SetCoachSkill(skill, rank == LegacyCoachSkillCatalog.MaximumRank ? (byte)(rank - 1) : (byte)(rank + 1));
            }
            candidate = preview.PreviewBytes;

            string destinationPath;
            if (preserveOutput)
            {
                string configuredOutputPath = Environment.GetEnvironmentVariable("TSSE_REAL_SAVE_COPY_OUTPUT_PATH")!;
                Assert.True(Path.IsPathFullyQualified(configuredOutputPath),
                    "TSSE_REAL_SAVE_COPY_OUTPUT_PATH must be an absolute path inside the system temporary directory.");
                destinationPath = Path.GetFullPath(configuredOutputPath);
                string temporaryRoot = Path.GetFullPath(Path.GetTempPath());
                string temporaryRootWithSeparator = Path.TrimEndingDirectorySeparator(temporaryRoot) + Path.DirectorySeparatorChar;
                StringComparison pathComparison = OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
                Assert.True(destinationPath.StartsWith(temporaryRootWithSeparator, pathComparison),
                    "The preserved candidate must be inside the system temporary directory.");
                Assert.Equal(".sii", Path.GetExtension(destinationPath), ignoreCase: true);
                Assert.True(Directory.Exists(Path.GetDirectoryName(destinationPath)));
                Assert.False(File.Exists(destinationPath) || Directory.Exists(destinationPath),
                    "The candidate destination must be new; this test never overwrites an existing file.");
            }
            else
            {
                directory = CreateTempDirectory();
                destinationPath = Path.Combine(directory, "candidate.sii");
            }

            LegacyBinaryTextSaveCopyResult result = LegacyBinaryTextSaveCopyWriter.WriteNewCopy(
                sourcePath, destinationPath, payload!, candidate);

            Assert.Equal(LegacyBinaryTextSaveCopyStatus.Success, result.Status);
            Assert.True(result.SourceContainerAuthenticationUnverified);
            Assert.False(result.GameLoadCompatibilityVerified);
            Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(sourcePath)));
            outputBytes = File.ReadAllBytes(destinationPath);
            SiiEncodedText output = SiiEncodedText.Parse(outputBytes);
            Assert.Empty(output.Syntax.OpaqueLines);
            Assert.Equal("SiiNunit", output.Syntax.Blocks[0].Type);
            Assert.True(careerUndoRedoMatches,
                "Present legacy career skills in the supplied binary copy must retain exact payload bytes through undo and redo.");
        }
        finally
        {
            if (directory is not null && Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
            CryptographicOperations.ZeroMemory(sourceBytes);
            CryptographicOperations.ZeroMemory(sourceHash);
            if (payload is not null) CryptographicOperations.ZeroMemory(payload);
            if (candidate is not null) CryptographicOperations.ZeroMemory(candidate);
            if (outputBytes is not null) CryptographicOperations.ZeroMemory(outputBytes);
        }
    }

    [Fact]
    public void RawBsiiCopyWriterRejectsUnknownFieldChangesAndCreatesNoOutput()
    {
        byte[] original = BinaryProfileFixture();
        byte[] edited = (byte[])original.Clone();
        ExperimentalBinaryBlock bank = Assert.Single(ExperimentalBinarySiiReader.Read(original), block => block.Type == "bank");
        ExperimentalBinaryRawField unknown = bank.RawFields["mod_blob"];
        edited[unknown.ByteOffset + sizeof(uint)] ^= 1;

        string directory = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(directory, "source.sii");
            string destinationPath = Path.Combine(directory, "edited-copy.bsii-diagnostic");
            File.WriteAllBytes(sourcePath, original);
            byte[] originalHash = SHA256.HashData(File.ReadAllBytes(sourcePath));

            LegacyBinaryProfileCopyResult result = LegacyBinaryProfileCopyWriter.WriteNewRawBsiiCopy(
                sourcePath, destinationPath, original, edited);

            Assert.Equal(LegacyBinaryProfileCopyStatus.UnapprovedFieldChanged, result.Status);
            Assert.False(File.Exists(destinationPath));
            Assert.Equal(originalHash, SHA256.HashData(File.ReadAllBytes(sourcePath)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RawBsiiCopyWriterRejectsCareerSkillValuesOutsideTheObservedLegacyRange()
    {
        byte[] original = BinaryProfileFixture(includeCareerSkills: true);
        byte[] edited = (byte[])original.Clone();
        ExperimentalBinaryBlock economy = Assert.Single(ExperimentalBinarySiiReader.Read(original), block => block.Type == "economy");
        ExperimentalBinaryRawField skill = economy.RawFields["long_dist"];
        BinaryPrimitives.WriteUInt32LittleEndian(edited.AsSpan(skill.ByteOffset, sizeof(uint)), 7);

        string directory = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(directory, "source.sii");
            string destinationPath = Path.Combine(directory, "invalid-skill.bsii-diagnostic");
            File.WriteAllBytes(sourcePath, original);

            LegacyBinaryProfileCopyResult result = LegacyBinaryProfileCopyWriter.WriteNewRawBsiiCopy(
                sourcePath, destinationPath, original, edited);

            Assert.Equal(LegacyBinaryProfileCopyStatus.CandidateInvalid, result.Status);
            Assert.False(File.Exists(destinationPath));
            Assert.Equal(original, File.ReadAllBytes(sourcePath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RawBsiiCopyWriterRejectsSourceThatDoesNotMatchPreview()
    {
        byte[] previewSource = BinaryProfileFixture();
        byte[] diskSource = BinaryProfileFixture(experience: 43);
        LegacyBinaryProfilePreview preview = CreatePreview(previewSource);
        preview.Apply(preview.Current with { Balance = 99 });

        string directory = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(directory, "source.sii");
            string destinationPath = Path.Combine(directory, "edited-copy.bsii-diagnostic");
            File.WriteAllBytes(sourcePath, diskSource);

            LegacyBinaryProfileCopyResult result = LegacyBinaryProfileCopyWriter.WriteNewRawBsiiCopy(
                sourcePath, destinationPath, previewSource, preview.PreviewBytes);

            Assert.Equal(LegacyBinaryProfileCopyStatus.PreviewSourceMismatch, result.Status);
            Assert.False(File.Exists(destinationPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RawBsiiCopyWriterNeverOverwritesAnExistingDestination()
    {
        byte[] payload = BinaryProfileFixture();
        LegacyBinaryProfilePreview preview = CreatePreview(payload);
        preview.Apply(preview.Current with { Balance = 99 });
        string directory = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(directory, "source.sii");
            string destinationPath = Path.Combine(directory, "edited-copy.bsii-diagnostic");
            byte[] existing = "leave existing destination untouched"u8.ToArray();
            File.WriteAllBytes(sourcePath, payload);
            File.WriteAllBytes(destinationPath, existing);

            LegacyBinaryProfileCopyResult result = LegacyBinaryProfileCopyWriter.WriteNewRawBsiiCopy(
                sourcePath, destinationPath, payload, preview.PreviewBytes);

            Assert.Equal(LegacyBinaryProfileCopyStatus.DestinationAlreadyExists, result.Status);
            Assert.Equal(existing, File.ReadAllBytes(destinationPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RawBsiiCopyWriterDoesNotCreateOutputForUnchangedPreview()
    {
        byte[] payload = BinaryProfileFixture();
        LegacyBinaryProfilePreview preview = CreatePreview(payload);
        string directory = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(directory, "source.sii");
            string destinationPath = Path.Combine(directory, "edited-copy.bsii-diagnostic");
            File.WriteAllBytes(sourcePath, payload);

            LegacyBinaryProfileCopyResult result = LegacyBinaryProfileCopyWriter.WriteNewRawBsiiCopy(
                sourcePath, destinationPath, payload, preview.PreviewBytes);

            Assert.Equal(LegacyBinaryProfileCopyStatus.NoChanges, result.Status);
            Assert.False(File.Exists(destinationPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RawBsiiCopyWriterRejectsGameSaveExtension()
    {
        byte[] payload = BinaryProfileFixture();
        LegacyBinaryProfilePreview preview = CreatePreview(payload);
        preview.Apply(preview.Current with { Balance = 99 });
        string directory = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(directory, "source.sii");
            string destinationPath = Path.Combine(directory, "game.sii");
            File.WriteAllBytes(sourcePath, payload);

            LegacyBinaryProfileCopyResult result = LegacyBinaryProfileCopyWriter.WriteNewRawBsiiCopy(
                sourcePath, destinationPath, payload, preview.PreviewBytes);

            Assert.Equal(LegacyBinaryProfileCopyStatus.UnsafeDestinationExtension, result.Status);
            Assert.False(File.Exists(destinationPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RawBsiiCopyWriterRejectsChangedStructuralBytesEvenWhenTheyDecodeToTheSameBlockShape()
    {
        byte[] original = BinaryProfileFixture(duplicateBankStructure: true);
        byte[] edited = (byte[])original.Clone();
        ExperimentalBinaryBlock bank = Assert.Single(ExperimentalBinarySiiReader.Read(original), block => block.Type == "bank");
        int blockKindOffset = bank.RawFields["money_account"].ByteOffset - sizeof(uint) - 1 - sizeof(ulong);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(blockKindOffset, sizeof(uint))));
        BinaryPrimitives.WriteUInt32LittleEndian(edited.AsSpan(blockKindOffset, sizeof(uint)), 3);

        string directory = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(directory, "source.bsii-diagnostic");
            string destinationPath = Path.Combine(directory, "edited-copy.bsii-diagnostic");
            File.WriteAllBytes(sourcePath, original);

            LegacyBinaryProfileCopyResult result = LegacyBinaryProfileCopyWriter.WriteNewRawBsiiCopy(
                sourcePath, destinationPath, original, edited);

            Assert.Equal(LegacyBinaryProfileCopyStatus.StructureChanged, result.Status);
            Assert.False(File.Exists(destinationPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static LegacyBinaryProfilePreview CreatePreview(byte[] bytes)
    {
        ExperimentalBinaryBlock economy = Assert.Single(
            ExperimentalBinarySiiReader.Read(bytes), block => block.Type == "economy");
        return new LegacyBinaryProfilePreview(bytes, economy.Identifier!);
    }

    private static byte[] BinaryProfileFixture(
        bool includeCoachExperience = true,
        bool includeCoachSkill = false,
        uint experience = 42,
        uint coachExperienceTypeCode = 0x25,
        uint coachSkillTypeCode = 0x25,
        long coachExperience = 7,
        bool duplicateBankStructure = false,
        bool includeCareerSkills = false,
        uint careerSkillTypeCode = 0x27,
        byte careerSkillValue = 2)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write("BSII"u8);
        writer.Write(3u);

        Structure(writer, 1, "bank", (0x31, "money_account"), (0x01, "mod_blob"));
        if (duplicateBankStructure)
            Structure(writer, 3, "bank", (0x31, "money_account"), (0x01, "mod_blob"));
        writer.Write(1u);
        WriteIdentity(writer, 0x77);
        writer.Write(123456789L);
        WriteString(writer, "preserve bank unknown field");

        var economyFields = new List<(uint Type, string Name)>
        {
            (0x3b, "bank"),
            (0x27, "experience_points")
        };
        if (includeCareerSkills)
            economyFields.AddRange(LegacyProfileSkillCatalog.FieldNames.Select(name => (careerSkillTypeCode, name)));
        if (includeCoachExperience)
            economyFields.Add((coachExperienceTypeCode, "bus_experience_points"));
        if (includeCoachSkill)
            economyFields.Add((coachSkillTypeCode, "long_duty"));
        economyFields.Add((0x01, "mod_blob"));
        Structure(writer, 2, "economy", economyFields.ToArray());
        writer.Write(2u);
        WriteIdentity(writer, 0x88);
        WriteIdentity(writer, 0x77); // Existing bank reference uses the raw bank block identity.
        writer.Write(experience);
        if (includeCareerSkills)
        {
            foreach (string name in LegacyProfileSkillCatalog.FieldNames)
            {
                byte value = name == "adr" ? (byte)5 : careerSkillValue;
                if (careerSkillTypeCode == 0x25)
                    writer.Write((int)value);
                else if (careerSkillTypeCode == 0x27)
                    writer.Write((uint)value);
                else
                    throw new ArgumentOutOfRangeException(nameof(careerSkillTypeCode));
            }
        }
        if (includeCoachExperience)
        {
            if (coachExperienceTypeCode == 0x25)
                writer.Write(checked((int)coachExperience));
            else if (coachExperienceTypeCode == 0x27)
                writer.Write(checked((uint)coachExperience));
            else
                throw new ArgumentOutOfRangeException(nameof(coachExperienceTypeCode));
        }
        if (includeCoachSkill)
            writer.Write(2);
        WriteString(writer, "preserve economy unknown field");

        writer.Write(0u);
        writer.Write((byte)0);
        return stream.ToArray();
    }

    private static void Structure(BinaryWriter writer, uint id, string name, params (uint Type, string Name)[] fields)
    {
        writer.Write(0u);
        writer.Write((byte)1);
        writer.Write(id);
        WriteString(writer, name);
        foreach ((uint type, string fieldName) in fields)
        {
            writer.Write(type);
            WriteString(writer, fieldName);
        }
        writer.Write(0u);
    }

    private static void WriteIdentity(BinaryWriter writer, ulong rawValue)
    {
        writer.Write((byte)0xff);
        writer.Write(rawValue);
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        writer.Write((uint)bytes.Length);
        writer.Write(bytes);
    }

    private static byte[] EncryptScsC(byte[] payload)
    {
        using var compressedStream = new MemoryStream();
        using (var zlib = new ZLibStream(compressedStream, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(payload);
        byte[] compressed = compressedStream.ToArray();
        int paddedLength = checked((compressed.Length + 15) / 16 * 16);
        Array.Resize(ref compressed, paddedLength);

        byte[] iv = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();
        byte[] ciphertext;
        using (Aes aes = Aes.Create())
        {
            aes.Key = ScsKey;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.None;
            using ICryptoTransform encryptor = aes.CreateEncryptor();
            ciphertext = encryptor.TransformFinalBlock(compressed, 0, compressed.Length);
        }

        byte[] result = new byte[56 + ciphertext.Length];
        "ScsC"u8.CopyTo(result);
        iv.CopyTo(result, 36);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(52, sizeof(uint)), (uint)payload.Length);
        ciphertext.CopyTo(result, 56);
        return result;
    }

    private static string CreateTempDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "tsse-binary-copy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
