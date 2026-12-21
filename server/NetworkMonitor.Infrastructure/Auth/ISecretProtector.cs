namespace NetworkMonitor.Infrastructure.Auth;

public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string stored);
}

public sealed class PassthroughSecretProtector : ISecretProtector
{
    public string Protect(string plaintext) => plaintext;
    public string Unprotect(string stored) => stored;
}
