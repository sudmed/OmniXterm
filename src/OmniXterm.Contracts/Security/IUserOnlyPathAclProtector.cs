namespace OmniXterm.Contracts.Security;

public interface IUserOnlyPathAclProtector
{
    void ProtectDirectory(string directoryPath);

    void ProtectFile(string filePath);
}
