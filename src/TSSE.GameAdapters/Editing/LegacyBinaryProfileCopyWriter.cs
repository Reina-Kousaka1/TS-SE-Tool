using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using TSSE.Core.IO;
using TSSE.Savegames.Diagnostics;

namespace TSSE.GameAdapters.Editing;

/// <summary>
/// Writes an edited, unwrapped BSII diagnostic artifact to a new file after validating that
/// only the existing profile scalars supported by <see cref="LegacyBinaryProfilePreview"/>
/// changed. The .bsii-diagnostic output is not a game save. This does not write
/// ScsC, authenticate an ScsC header, or confirm that the game accepts the output.
/// </summary>
internal static class LegacyBinaryProfileCopyWriter
{
    private const uint Int32Type = 0x25;
    private const uint UInt32Type = 0x27;
    private const uint Int64Type = 0x31;

    internal static LegacyBinaryProfileCopyResult WriteNewRawBsiiCopy(
        string sourcePath,
        string destinationPath,
        ReadOnlySpan<byte> expectedOriginalPayload,
        ReadOnlySpan<byte> editedPayload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        string source;
        string destination;
        try
        {
            source = Path.GetFullPath(sourcePath);
            destination = Path.GetFullPath(destinationPath);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return new(LegacyBinaryProfileCopyStatus.PathRejected);
        }

        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(source, destination, pathComparison))
            return new(LegacyBinaryProfileCopyStatus.SourceAndDestinationSame);

        if (!Path.GetFileName(destination).EndsWith(".bsii-diagnostic", StringComparison.OrdinalIgnoreCase))
            return new(LegacyBinaryProfileCopyStatus.UnsafeDestinationExtension);

        if (expectedOriginalPayload.Length is <= 0 or > SiiSaveContainerDecoder.MaximumInflatedBytes ||
            editedPayload.Length is <= 0 or > SiiSaveContainerDecoder.MaximumInflatedBytes)
            return new(LegacyBinaryProfileCopyStatus.CandidateInvalid);

        byte[] expected = expectedOriginalPayload.ToArray();
        byte[] edited = editedPayload.ToArray();
        byte[]? sourceBytes = null;
        byte[]? secondRead = null;
        byte[]? finalSourceRead = null;
        byte[]? stagedBytes = null;
        string? stagedPath = null;
        bool stagedFileCreated = false;
        bool sourceAuthenticationUnverified = false;
        try
        {
            string? outputDirectory = Path.GetDirectoryName(destination);
            if (string.IsNullOrEmpty(outputDirectory) || !Directory.Exists(outputDirectory))
                return new(LegacyBinaryProfileCopyStatus.PathRejected);

            if (FileSystemPathSafety.ContainsReparsePointInPath(source) ||
                FileSystemPathSafety.ContainsReparsePointInPath(destination))
                return new(LegacyBinaryProfileCopyStatus.LinkedPathRejected);

            if (Directory.Exists(destination) || File.Exists(destination))
                return new(LegacyBinaryProfileCopyStatus.DestinationAlreadyExists);

            using var sourceStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (sourceStream.Length is <= 0 or > SiiSaveContainerDecoder.MaximumFileBytes)
                return new(LegacyBinaryProfileCopyStatus.SourceSizeRejected);

            sourceBytes = ReadExactly(sourceStream);
            sourceStream.Position = 0;
            secondRead = ReadExactly(sourceStream);
            if (!sourceBytes.AsSpan().SequenceEqual(secondRead) || sourceStream.ReadByte() != -1)
                return new(LegacyBinaryProfileCopyStatus.SourceChangedDuringRead);

            SiiDecodedSave decoded;
            try
            {
                decoded = SiiSaveContainerDecoder.Decode(sourceBytes);
            }
            catch (Exception exception) when (exception is SiiSaveContainerException or ExperimentalBinarySiiException or
                TSSE.Savegames.Syntax.SiiSyntaxException or InvalidDataException or ArgumentException)
            {
                return new(LegacyBinaryProfileCopyStatus.SourceUnsupported);
            }

            using (decoded)
            {
                sourceAuthenticationUnverified = decoded.ContainerAuthenticationUnverified;
                if (decoded.Format != SiiPayloadFormat.Binary)
                    return new(LegacyBinaryProfileCopyStatus.SourceNotBinary, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);

                ReadOnlyMemory<byte> decodedSourcePayload = decoded.Payload;
                try
                {
                    if (!decodedSourcePayload.Span.SequenceEqual(expected))
                        return new(LegacyBinaryProfileCopyStatus.PreviewSourceMismatch, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
                }
                finally
                {
                    ClearPayloadSnapshot(decodedSourcePayload);
                }

                LegacyBinaryProfileCopyStatus? validation = ValidateEditedPayload(expected, edited);
                if (validation is LegacyBinaryProfileCopyStatus rejected)
                    return new(rejected, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);

                string fileName = Path.GetFileName(destination);
                stagedPath = Path.Combine(outputDirectory, $".{fileName}.tsse-{Guid.NewGuid():N}.tmp");
                using (var stagedStream = new FileStream(
                    stagedPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 64 * 1024,
                    FileOptions.WriteThrough))
                {
                    stagedFileCreated = true;
                    stagedStream.Write(edited);
                    stagedStream.Flush(flushToDisk: true);
                }

                stagedBytes = File.ReadAllBytes(stagedPath);
                if (stagedBytes.Length == 0 || !stagedBytes.AsSpan().SequenceEqual(edited))
                    return new(LegacyBinaryProfileCopyStatus.ValidationFailed, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);

                using (SiiDecodedSave staged = SiiSaveContainerDecoder.Decode(stagedBytes))
                {
                    ReadOnlyMemory<byte> stagedPayload = staged.Payload;
                    try
                    {
                        if (staged.Format != SiiPayloadFormat.Binary || !stagedPayload.Span.SequenceEqual(edited))
                            return new(LegacyBinaryProfileCopyStatus.ValidationFailed, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
                    }
                    finally
                    {
                        ClearPayloadSnapshot(stagedPayload);
                    }
                }

                sourceStream.Position = 0;
                finalSourceRead = ReadExactly(sourceStream);
                if (!sourceBytes.AsSpan().SequenceEqual(finalSourceRead) || sourceStream.ReadByte() != -1)
                    return new(LegacyBinaryProfileCopyStatus.SourceChangedDuringRead, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);

                File.Move(stagedPath, destination, overwrite: false);
                stagedFileCreated = false;
                return new(
                    LegacyBinaryProfileCopyStatus.Success,
                    edited.Length,
                    sourceAuthenticationUnverified,
                    GameLoadCompatibilityVerified: false);
            }
        }
        catch (IOException) when (File.Exists(destination) || Directory.Exists(destination))
        {
            return new(LegacyBinaryProfileCopyStatus.DestinationAlreadyExists, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException or SiiSaveContainerException or ExperimentalBinarySiiException)
        {
            return new(LegacyBinaryProfileCopyStatus.IoOrValidationFailure, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
        }
        finally
        {
            if (stagedFileCreated && stagedPath is not null)
            {
                try { File.Delete(stagedPath); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
            }
            CryptographicOperations.ZeroMemory(expected);
            CryptographicOperations.ZeroMemory(edited);
            if (sourceBytes is not null) CryptographicOperations.ZeroMemory(sourceBytes);
            if (secondRead is not null) CryptographicOperations.ZeroMemory(secondRead);
            if (finalSourceRead is not null) CryptographicOperations.ZeroMemory(finalSourceRead);
            if (stagedBytes is not null) CryptographicOperations.ZeroMemory(stagedBytes);
        }
    }

    internal static LegacyBinaryProfileCopyStatus? ValidateEditedPayload(byte[] original, byte[] edited)
    {
        if (original.AsSpan().SequenceEqual(edited))
            return LegacyBinaryProfileCopyStatus.NoChanges;
        if (original.Length != edited.Length)
            return LegacyBinaryProfileCopyStatus.StructureChanged;

        IReadOnlyList<ExperimentalBinaryBlock> before;
        IReadOnlyList<ExperimentalBinaryBlock> after;
        try
        {
            before = ExperimentalBinarySiiReader.Read(original);
            after = ExperimentalBinarySiiReader.Read(edited);
        }
        catch (ExperimentalBinarySiiException)
        {
            return LegacyBinaryProfileCopyStatus.CandidateInvalid;
        }

        if (before.Count != after.Count)
            return LegacyBinaryProfileCopyStatus.StructureChanged;

        ExperimentalBinaryBlock[] economies = before.Where(block => block.Type == "economy").ToArray();
        if (economies.Length != 1 || !TryFindLinkedBank(before, economies[0], out ExperimentalBinaryBlockIdentifier? bankId))
            return LegacyBinaryProfileCopyStatus.ProfileStructureUnsupported;

        int changedFields = 0;
        var approvedChangedRanges = new List<(int Start, int End)>();
        for (int blockIndex = 0; blockIndex < before.Count; blockIndex++)
        {
            ExperimentalBinaryBlock oldBlock = before[blockIndex];
            ExperimentalBinaryBlock newBlock = after[blockIndex];
            if (!SameStructure(oldBlock, newBlock))
                return LegacyBinaryProfileCopyStatus.StructureChanged;

            foreach ((string fieldName, ExperimentalBinaryRawField oldField) in oldBlock.RawFields)
            {
                if (!newBlock.RawFields.TryGetValue(fieldName, out ExperimentalBinaryRawField? newField) || newField is null ||
                    oldField.TypeCode != newField.TypeCode || oldField.ByteOffset != newField.ByteOffset ||
                    oldField.Bytes.Count != newField.Bytes.Count)
                    return LegacyBinaryProfileCopyStatus.StructureChanged;
                if (oldField.Bytes.SequenceEqual(newField.Bytes))
                    continue;

                changedFields++;
                if (!IsApprovedScalar(oldBlock, fieldName, oldField, newField, bankId!))
                    return LegacyBinaryProfileCopyStatus.UnapprovedFieldChanged;
                if (!HasValidEditedScalar(oldBlock.Type, fieldName, oldField.TypeCode, newField.Bytes))
                    return LegacyBinaryProfileCopyStatus.CandidateInvalid;
                approvedChangedRanges.Add((oldField.ByteOffset, checked(oldField.ByteOffset + oldField.Bytes.Count)));
            }
        }

        if (!OnlyApprovedBytesChanged(original, edited, approvedChangedRanges))
            return LegacyBinaryProfileCopyStatus.StructureChanged;

        return changedFields == 0 ? LegacyBinaryProfileCopyStatus.NoChanges : null;
    }

    private static bool OnlyApprovedBytesChanged(
        ReadOnlySpan<byte> original,
        ReadOnlySpan<byte> edited,
        List<(int Start, int End)> approvedRanges)
    {
        approvedRanges.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        int rangeIndex = 0;
        for (int offset = 0; offset < original.Length; offset++)
        {
            while (rangeIndex < approvedRanges.Count && offset >= approvedRanges[rangeIndex].End)
                rangeIndex++;

            bool insideApprovedRange = rangeIndex < approvedRanges.Count &&
                offset >= approvedRanges[rangeIndex].Start && offset < approvedRanges[rangeIndex].End;
            if (!insideApprovedRange && original[offset] != edited[offset])
                return false;
        }

        return true;
    }

    private static bool SameStructure(ExperimentalBinaryBlock left, ExperimentalBinaryBlock right)
    {
        if (left.Type != right.Type || left.BinaryVersion != right.BinaryVersion ||
            !SameIdentifier(left.Identifier, right.Identifier) ||
            left.FieldDefinitions.Count != right.FieldDefinitions.Count ||
            left.RawFields.Count != right.RawFields.Count)
            return false;

        for (int index = 0; index < left.FieldDefinitions.Count; index++)
        {
            ExperimentalBinaryFieldDefinition leftField = left.FieldDefinitions[index];
            ExperimentalBinaryFieldDefinition rightField = right.FieldDefinitions[index];
            if (leftField.Name != rightField.Name || leftField.TypeCode != rightField.TypeCode ||
                leftField.OrdinalValues.Count != rightField.OrdinalValues.Count ||
                leftField.OrdinalValues.Any(pair => !rightField.OrdinalValues.TryGetValue(pair.Key, out string? value) || value != pair.Value))
                return false;
        }
        return true;
    }

    private static bool TryFindLinkedBank(
        IReadOnlyList<ExperimentalBinaryBlock> blocks,
        ExperimentalBinaryBlock economy,
        out ExperimentalBinaryBlockIdentifier? bankId)
    {
        bankId = null;
        if (!economy.ReferenceFields.TryGetValue("bank", out ExperimentalBinaryReference? reference) || reference is null ||
            reference.IsNullMarker || reference.TypeCode is not (0x39 or 0x3b or 0x3d))
            return false;

        ExperimentalBinaryBlock[] matches = blocks.Where(block => block.Type == "bank" &&
            SameIdentifier(block.Identifier, reference.Marker, reference.RawParts)).ToArray();
        if (matches.Length != 1 || matches[0].Identifier is null)
            return false;
        bankId = matches[0].Identifier;
        return true;
    }

    private static bool IsApprovedScalar(
        ExperimentalBinaryBlock block,
        string fieldName,
        ExperimentalBinaryRawField oldField,
        ExperimentalBinaryRawField newField,
        ExperimentalBinaryBlockIdentifier bankId)
    {
        if (block.Type == "bank" && fieldName == "money_account" &&
            SameIdentifier(block.Identifier, bankId) && oldField.TypeCode == Int64Type &&
            oldField.Bytes.Count == sizeof(long) && newField.Bytes.Count == sizeof(long))
            return true;

        if (block.Type != "economy" || oldField.Bytes.Count != sizeof(uint) || newField.Bytes.Count != sizeof(uint))
            return false;

        if (fieldName == "experience_points")
            return oldField.TypeCode == UInt32Type;
        if (fieldName == "bus_experience_points")
            return oldField.TypeCode is Int32Type or UInt32Type;
        if (LegacyCoachSkillCatalog.FieldNames.Contains(fieldName, StringComparer.Ordinal))
            return oldField.TypeCode == UInt32Type;
        return LegacyProfileSkillCatalog.Contains(fieldName) && (oldField.TypeCode is Int32Type or UInt32Type);
    }

    private static bool HasValidEditedScalar(string blockType, string fieldName, uint typeCode, IReadOnlyList<byte> bytes)
    {
        byte[] value = bytes.ToArray();
        if (blockType == "bank" && fieldName == "money_account")
            return typeCode == Int64Type && value.Length == sizeof(long);

        if (blockType != "economy" || value.Length != sizeof(uint))
            return false;

        if (fieldName == "bus_experience_points" && typeCode == Int32Type)
            return true;

        uint raw = BinaryPrimitives.ReadUInt32LittleEndian(value);
        if (typeCode == UInt32Type && (fieldName == "experience_points" || fieldName == "bus_experience_points"))
            return raw != uint.MaxValue;
        if (typeCode == UInt32Type && LegacyCoachSkillCatalog.FieldNames.Contains(fieldName, StringComparer.Ordinal))
            return raw <= LegacyCoachSkillCatalog.MaximumRank;
        if (LegacyProfileSkillCatalog.Contains(fieldName))
        {
            byte maximum = LegacyProfileSkillCatalog.MaximumRank(fieldName);
            if (typeCode == Int32Type)
            {
                int signed = BinaryPrimitives.ReadInt32LittleEndian(value);
                return signed >= 0 && signed <= maximum;
            }
            return typeCode == UInt32Type && raw <= maximum;
        }
        return false;
    }

    private static bool SameIdentifier(ExperimentalBinaryBlockIdentifier? left, ExperimentalBinaryBlockIdentifier? right) =>
        left is not null && right is not null && SameIdentifier(left, right.Marker, right.RawParts);

    private static bool SameIdentifier(ExperimentalBinaryBlockIdentifier? left, byte marker, IReadOnlyList<ulong> rawParts) =>
        left is not null && left.Marker == marker && left.RawParts.SequenceEqual(rawParts);

    private static byte[] ReadExactly(FileStream stream)
    {
        if (stream.Length is <= 0 or > SiiSaveContainerDecoder.MaximumFileBytes)
            throw new InvalidDataException("The source exceeds the configured file-size bounds.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static void ClearPayloadSnapshot(ReadOnlyMemory<byte> payload)
    {
        if (MemoryMarshal.TryGetArray(payload, out ArraySegment<byte> snapshot) && snapshot.Array is not null)
            CryptographicOperations.ZeroMemory(snapshot.AsSpan());
    }
}

internal sealed record LegacyBinaryProfileCopyResult(
    LegacyBinaryProfileCopyStatus Status,
    int? BytesWritten = null,
    bool SourceContainerAuthenticationUnverified = false,
    bool GameLoadCompatibilityVerified = false);

internal enum LegacyBinaryProfileCopyStatus
{
    Success,
    PathRejected,
    LinkedPathRejected,
    SourceAndDestinationSame,
    UnsafeDestinationExtension,
    DestinationAlreadyExists,
    SourceSizeRejected,
    SourceChangedDuringRead,
    SourceUnsupported,
    SourceNotBinary,
    PreviewSourceMismatch,
    NoChanges,
    StructureChanged,
    ProfileStructureUnsupported,
    CandidateInvalid,
    UnapprovedFieldChanged,
    ValidationFailed,
    IoOrValidationFailure
}
