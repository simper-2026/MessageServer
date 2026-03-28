namespace MessageServer.UI.Security;

using System.Security.Cryptography;

internal interface IPublicKeySignatureVerifier
{
    bool Verify(byte[] data, byte[] signature);
}

internal sealed class RsaPublicKeySignatureVerifier : IPublicKeySignatureVerifier
{
    private readonly RSA _rsa = RSA.Create();

    public RsaPublicKeySignatureVerifier(string publicKeyPem)
    {
        _rsa.ImportFromPem(publicKeyPem);
    }

    public bool Verify(byte[] data, byte[] signature)
    {
        return _rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }
}

internal sealed class EcdsaPublicKeySignatureVerifier : IPublicKeySignatureVerifier
{
    private readonly ECDsa _ecdsa = ECDsa.Create();

    public EcdsaPublicKeySignatureVerifier(string publicKeyPem)
    {
        _ecdsa.ImportFromPem(publicKeyPem);
    }

    public bool Verify(byte[] data, byte[] signature)
    {
        return _ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256);
    }
}
