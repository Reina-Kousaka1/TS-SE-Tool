using System.Runtime.InteropServices;
using System.Security.Cryptography;
using TSSE.Core.IO;
using TSSE.Savegames.Diagnostics;
using TSSE.Savegames.Syntax;

namespace TSSE.GameAdapters.Editing;

/// <summary>
/// Internal experimental route from an explicitly supplied binary profile preview to a new
/// plain-text SII file. This does not reconstruct ScsC or establish game-load compatibility.
/// </summary>
internal static class LegacyBinaryTextSaveCopyWriter
{
    internal static LegacyBinaryTextSaveCopyResult WriteNewCopy(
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
            return new(LegacyBinaryTextSaveCopyStatus.PathRejected);
        }

        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(source, destination, pathComparison))
            return new(LegacyBinaryTextSaveCopyStatus.SourceAndDestinationSame);
        if (!string.Equals(Path.GetExtension(destination), ".sii", StringComparison.OrdinalIgnoreCase))
            return new(LegacyBinaryTextSaveCopyStatus.UnsafeDestinationExtension);
        if (expectedOriginalPayload.Length is <= 0 or > SiiSaveContainerDecoder.MaximumInflatedBytes ||
            editedPayload.Length is <= 0 or > SiiSaveContainerDecoder.MaximumInflatedBytes)
            return new(LegacyBinaryTextSaveCopyStatus.CandidateInvalid);

        byte[] expected = expectedOriginalPayload.ToArray();
        byte[] edited = editedPayload.ToArray();
        byte[]? sourceBytes = null;
        byte[]? secondRead = null;
        byte[]? finalSourceRead = null;
        byte[]? originalText = null;
        byte[]? candidateText = null;
        byte[]? stagedBytes = null;
        string? stagedPath = null;
        bool stagedFileCreated = false;
        bool sourceAuthenticationUnverified = false;
        try
        {
            string? outputDirectory = Path.GetDirectoryName(destination);
            if (string.IsNullOrEmpty(outputDirectory) || !Directory.Exists(outputDirectory))
                return new(LegacyBinaryTextSaveCopyStatus.PathRejected);
            if (FileSystemPathSafety.ContainsReparsePointInPath(source) ||
                FileSystemPathSafety.ContainsReparsePointInPath(destination))
                return new(LegacyBinaryTextSaveCopyStatus.LinkedPathRejected);
            if (Directory.Exists(destination) || File.Exists(destination))
                return new(LegacyBinaryTextSaveCopyStatus.DestinationAlreadyExists);

            using var sourceStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (sourceStream.Length is <= 0 or > SiiSaveContainerDecoder.MaximumFileBytes)
                return new(LegacyBinaryTextSaveCopyStatus.SourceSizeRejected);

            sourceBytes = ReadExactly(sourceStream);
            sourceStream.Position = 0;
            secondRead = ReadExactly(sourceStream);
            if (!sourceBytes.AsSpan().SequenceEqual(secondRead) || sourceStream.ReadByte() != -1)
                return new(LegacyBinaryTextSaveCopyStatus.SourceChangedDuringRead);

            SiiDecodedSave decoded;
            try
            {
                decoded = SiiSaveContainerDecoder.Decode(sourceBytes);
            }
            catch (Exception exception) when (exception is SiiSaveContainerException or ExperimentalBinarySiiException or
                SiiSyntaxException or InvalidDataException or ArgumentException)
            {
                return new(LegacyBinaryTextSaveCopyStatus.SourceUnsupported);
            }

            using (decoded)
            {
                sourceAuthenticationUnverified = decoded.ContainerAuthenticationUnverified;
                if (decoded.Format != SiiPayloadFormat.Binary)
                    return new(LegacyBinaryTextSaveCopyStatus.SourceNotBinary, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);

                ReadOnlyMemory<byte> sourcePayload = decoded.Payload;
                try
                {
                    if (!sourcePayload.Span.SequenceEqual(expected))
                        return new(LegacyBinaryTextSaveCopyStatus.PreviewSourceMismatch, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
                }
                finally
                {
                    ClearPayloadSnapshot(sourcePayload);
                }

                LegacyBinaryProfileCopyStatus? binaryValidation =
                    LegacyBinaryProfileCopyWriter.ValidateEditedPayload(expected, edited);
                if (binaryValidation == LegacyBinaryProfileCopyStatus.NoChanges)
                    return new(LegacyBinaryTextSaveCopyStatus.NoChanges, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
                if (binaryValidation is LegacyBinaryProfileCopyStatus rejected)
                    return new(LegacyBinaryTextSaveCopyStatus.CandidateRejected, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified,
                        BinaryRejection: rejected);

                try
                {
                    originalText = ExperimentalBinarySiiTextSerializer.Serialize(expected);
                    candidateText = ExperimentalBinarySiiTextSerializer.Serialize(edited);
                }
                catch (Exception exception) when (exception is ExperimentalBinaryTextSerializationException or
                    ExperimentalBinarySiiException or InvalidDataException or SiiSyntaxException or ArgumentException)
                {
                    return new(LegacyBinaryTextSaveCopyStatus.ConversionUnsupported, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
                }

                SiiSyntaxDocument originalDocument;
                SiiSyntaxDocument candidateDocument;
                try
                {
                    SiiEncodedText parsedOriginal = SiiEncodedText.Parse(originalText);
                    SiiEncodedText parsedCandidate = SiiEncodedText.Parse(candidateText);
                    originalDocument = parsedOriginal.Syntax;
                    candidateDocument = parsedCandidate.Syntax;
                    if (originalDocument.OpaqueLines.Count != 0 || candidateDocument.OpaqueLines.Count != 0 ||
                        !string.Equals(candidateDocument.ToText(), StrictUtf8Text(candidateText), StringComparison.Ordinal))
                        return new(LegacyBinaryTextSaveCopyStatus.ValidationFailed, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
                }
                catch (Exception exception) when (exception is InvalidDataException or SiiSyntaxException or ArgumentException)
                {
                    return new(LegacyBinaryTextSaveCopyStatus.ValidationFailed, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
                }

                IReadOnlyList<SiiSyntaxDifference> differences;
                try
                {
                    differences = SiiSyntaxComparison.Compare(originalDocument, candidateDocument);
                }
                catch (InvalidOperationException)
                {
                    return new(LegacyBinaryTextSaveCopyStatus.ValidationFailed, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
                }
                if (differences.Count == 0)
                    return new(LegacyBinaryTextSaveCopyStatus.NoChanges, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
                if (differences.Any(difference => difference.Kind != SiiSyntaxDifferenceKind.FieldChanged))
                    return new(LegacyBinaryTextSaveCopyStatus.StructureChanged, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
                if (differences.Any(difference => !IsApprovedTextField(difference)))
                    return new(LegacyBinaryTextSaveCopyStatus.UnapprovedFieldChanged, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);

                if (candidateText.Length is <= 0 or > SiiEncodedText.MaximumBytes)
                    return new(LegacyBinaryTextSaveCopyStatus.CandidateInvalid, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);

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
                    stagedStream.Write(candidateText);
                    stagedStream.Flush(flushToDisk: true);
                }

                using (var stagedReadStream = new FileStream(stagedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    stagedBytes = ReadExactly(stagedReadStream);
                if (stagedBytes.Length == 0 || !stagedBytes.AsSpan().SequenceEqual(candidateText))
                    return new(LegacyBinaryTextSaveCopyStatus.ValidationFailed, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
                try
                {
                    SiiEncodedText roundtrip = SiiEncodedText.Parse(stagedBytes);
                    if (roundtrip.Syntax.OpaqueLines.Count != 0 ||
                        !string.Equals(roundtrip.Syntax.ToText(), candidateDocument.ToText(), StringComparison.Ordinal) ||
                        SiiSyntaxComparison.Compare(candidateDocument, roundtrip.Syntax).Count != 0)
                        return new(LegacyBinaryTextSaveCopyStatus.ValidationFailed, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
                }
                catch (Exception exception) when (exception is InvalidDataException or SiiSyntaxException or InvalidOperationException or ArgumentException)
                {
                    return new(LegacyBinaryTextSaveCopyStatus.ValidationFailed, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
                }

                sourceStream.Position = 0;
                finalSourceRead = ReadExactly(sourceStream);
                if (!sourceBytes.AsSpan().SequenceEqual(finalSourceRead) || sourceStream.ReadByte() != -1)
                    return new(LegacyBinaryTextSaveCopyStatus.SourceChangedDuringRead, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);

                File.Move(stagedPath, destination, overwrite: false);
                stagedFileCreated = false;
                return new(
                    LegacyBinaryTextSaveCopyStatus.Success,
                    stagedBytes.Length,
                    sourceAuthenticationUnverified,
                    GameLoadCompatibilityVerified: false);
            }
        }
        catch (IOException) when (File.Exists(destination) || Directory.Exists(destination))
        {
            return new(LegacyBinaryTextSaveCopyStatus.DestinationAlreadyExists, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException or SiiSaveContainerException or ExperimentalBinarySiiException)
        {
            return new(LegacyBinaryTextSaveCopyStatus.IoOrValidationFailure, SourceContainerAuthenticationUnverified: sourceAuthenticationUnverified);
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
            if (originalText is not null) CryptographicOperations.ZeroMemory(originalText);
            if (candidateText is not null) CryptographicOperations.ZeroMemory(candidateText);
            if (stagedBytes is not null) CryptographicOperations.ZeroMemory(stagedBytes);
        }
    }

    private static bool IsApprovedTextField(SiiSyntaxDifference difference)
    {
        if (difference.BlockType == "bank")
            return difference.FieldName == "money_account";
        return difference.BlockType == "economy" && difference.FieldName is string fieldName &&
            (fieldName is "experience_points" or "bus_experience_points" ||
             LegacyCoachSkillCatalog.FieldNames.Contains(fieldName, StringComparer.Ordinal) ||
             LegacyProfileSkillCatalog.Contains(fieldName));
    }

    private static string StrictUtf8Text(byte[] bytes)
    {
        try { return new System.Text.UTF8Encoding(false, true).GetString(bytes); }
        catch (System.Text.DecoderFallbackException exception)
        {
            throw new InvalidDataException("The generated SII text is not valid UTF-8.", exception);
        }
    }

    private static byte[] ReadExactly(FileStream stream)
    {
        if (stream.Length is <= 0 or > SiiSaveContainerDecoder.MaximumFileBytes)
            throw new InvalidDataException("The binary source exceeds the configured file-size bounds.");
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

internal sealed record LegacyBinaryTextSaveCopyResult(
    LegacyBinaryTextSaveCopyStatus Status,
    int? BytesWritten = null,
    bool SourceContainerAuthenticationUnverified = false,
    bool GameLoadCompatibilityVerified = false,
    LegacyBinaryProfileCopyStatus? BinaryRejection = null);

internal enum LegacyBinaryTextSaveCopyStatus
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
    CandidateRejected,
    ConversionUnsupported,
    NoChanges,
    StructureChanged,
    UnapprovedFieldChanged,
    CandidateInvalid,
    ValidationFailed,
    IoOrValidationFailure
}
