namespace ChurnIntelligence.Domain.Modeling;

public static class ArtifactSha256Validator
{
    public const int ExpectedLength = 64;

    public static bool IsValid(string? digest)
    {
        if (digest is null || digest.Length != ExpectedLength)
        {
            return false;
        }

        for (var i = 0; i < digest.Length; i++)
        {
            var c = digest[i];
            var isLowerHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            if (!isLowerHex)
            {
                return false;
            }
        }

        return true;
    }
}
