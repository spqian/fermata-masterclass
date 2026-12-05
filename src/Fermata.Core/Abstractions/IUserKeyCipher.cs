namespace Fermata.Core.Abstractions;

public interface IUserKeyCipher
{
    string Encrypt(string plaintext, string associatedData);
    string Decrypt(string ciphertext, string associatedData);
}
