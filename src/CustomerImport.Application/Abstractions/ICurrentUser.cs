namespace CustomerImport.Application.Abstractions;

/// <summary>The authenticated caller of the current request, as stated by the validated access token.</summary>
public interface ICurrentUser
{
    Guid Id { get; }

    bool IsAdmin { get; }
}
