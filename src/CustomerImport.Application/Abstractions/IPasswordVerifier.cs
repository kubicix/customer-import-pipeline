namespace CustomerImport.Application.Abstractions;

public interface IPasswordVerifier
{
    /// <summary>True when <paramref name="password"/> matches the stored <paramref name="passwordHash"/>.</summary>
    bool Verify(string passwordHash, string password);
}
