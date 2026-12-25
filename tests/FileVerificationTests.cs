using Fosheptic.Scanner.Analysis;

namespace Fosheptic.Tests;

public sealed class FileVerificationTests
{
    [Fact]
    public void A_signed_file_that_was_changed_is_not_shown_as_signed()
    {
        // Part of .NET and signed by Microsoft inside the file itself.
        var signed = typeof(object).Assembly.Location;
        Assert.Equal("trusted-offline", BsodAndHardwareDiagnostics.VerifyFileHashAndSignature(signed).Signature);

        var copy = Path.Combine(Path.GetTempPath(), $"fosheptic-{Guid.NewGuid():N}.dll");
        try
        {
            var bytes = File.ReadAllBytes(signed);
            bytes[bytes.Length / 2] ^= 0xFF;
            File.WriteAllBytes(copy, bytes);
            Assert.Equal("digest-mismatch", BsodAndHardwareDiagnostics.VerifyFileHashAndSignature(copy).Signature);
        }
        finally
        {
            File.Delete(copy);
        }
    }
}
