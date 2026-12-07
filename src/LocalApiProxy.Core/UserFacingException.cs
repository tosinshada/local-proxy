namespace LocalApiProxy.Core;

/// <summary>A deliberately sanitized error that can safely be displayed without exposing upstream data.</summary>
public sealed class UserFacingException(string code, string message, Exception? inner = null)
    : InvalidOperationException(message, inner)
{
    public string Code { get; } = code;
}
