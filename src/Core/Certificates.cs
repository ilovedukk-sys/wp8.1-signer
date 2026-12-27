using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Wp81Signer.Core
{
    /// <summary>Сертификат, его закрытый ключ и промежуточные сертификаты.</summary>
    public sealed class SigningCertificate : IDisposable
    {
        readonly List<X509Certificate2> chain;

        internal SigningCertificate(X509Certificate2 certificate, RSA key, IEnumerable<X509Certificate2> chain)
        {
            Certificate = certificate;
            Key = key;
            this.chain = chain.ToList();
        }

        public X509Certificate2 Certificate { get; }

        /// <summary>Имя владельца в том виде, в каком его ждёт поле Publisher манифеста.</summary>
        public string Subject => Certificate.Subject;

        internal RSA Key { get; }

        internal IEnumerable<X509Certificate2> All => new[] { Certificate }.Concat(chain);

        public void Dispose()
        {
            Key.Dispose();
            foreach (X509Certificate2 item in All) item.Dispose();
        }
    }

    public static class Certificates
    {
        const string CodeSigning = "1.3.6.1.5.5.7.3.3";

        /// <summary>
        /// Создаёт сертификат для одной подписи. Хранить его незачем: новую версию телефон узнаёт по издателю, а не по ключу.
        /// Состав полей тот же, что у сертификата, с которым пакеты уже ставились на настоящий телефон.
        /// </summary>
        public static SigningCertificate CreateFor(string publisher)
        {
            RSA key = RSA.Create();
            key.KeySize = 2048;
            var request = new CertificateRequest(NameFor(publisher), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(CodeSigning) }, false));
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            // Сутки запаса: часы телефона и компьютера редко совпадают.
            DateTimeOffset now = DateTimeOffset.UtcNow;
            byte[] serial = Guid.NewGuid().ToByteArray();
            serial[0] = (byte)(serial[0] & 0x7F | 0x40); // Номер должен быть положительным и без нулей впереди.
            X509Certificate2 certificate = request.Create(request.SubjectName, X509SignatureGenerator.CreateForRSA(key, RSASignaturePadding.Pkcs1), now.AddDays(-1), now.AddYears(10), serial);
            return new SigningCertificate(certificate, key, new X509Certificate2[0]);
        }

        /// <summary>Издатель, под которым будет подписан пакет, если сертификат создаётся сам. Почти всегда это тот же издатель.</summary>
        public static string PublisherFor(string publisher) => NameFor(publisher).Name;

        static X500DistinguishedName NameFor(string publisher)
        {
            try
            {
                var name = new X500DistinguishedName(publisher);
                if (name.Name.Length > 0) return name;
            }
            catch (CryptographicException) { }
            return new X500DistinguishedName("CN=Developer");
        }

        /// <summary>Открывает файл .pfx или .p12.</summary>
        public static SigningCertificate Open(string path, string password)
        {
            byte[] file = File.ReadAllBytes(path);
            var items = new X509Certificate2Collection();
            try
            {
#if NETFRAMEWORK
                items.Import(file, password, X509KeyStorageFlags.EphemeralKeySet);
#else
                items = X509CertificateLoader.LoadPkcs12Collection(file, password, X509KeyStorageFlags.EphemeralKeySet);
#endif
            }
            catch (CryptographicException)
            {
                throw new WrongPasswordException(Lang.T("Сертификат не открылся: проверьте пароль и файл.", "Could not open the certificate: check the password and the file."));
            }

            X509Certificate2? own = items.Cast<X509Certificate2>().FirstOrDefault(item => item.HasPrivateKey);
            if (own == null) throw new SigningException(Lang.T("В файле нет закрытого ключа. Нужен .pfx, выгруженный вместе с ключом.", "There is no private key in the file. Export the .pfx together with its key."));
            RSA? key = own.GetRSAPrivateKey();
            if (key == null) throw new SigningException(Lang.T("Нужен сертификат с ключом RSA.", "The certificate must have an RSA key."));
            if (own.NotAfter < DateTime.Now) throw new SigningException(Lang.T($"Срок сертификата истёк {own.NotAfter:d}.", $"The certificate expired on {own.NotAfter:d}."));
            if (own.NotBefore > DateTime.Now) throw new SigningException(Lang.T($"Сертификат начнёт действовать {own.NotBefore:d}.", $"The certificate is not valid before {own.NotBefore:d}."));
            X509EnhancedKeyUsageExtension? usage = own.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
            if (usage != null && !usage.EnhancedKeyUsages.Cast<Oid>().Any(item => item.Value == CodeSigning))
            {
                throw new SigningException(Lang.T("Этот сертификат не предназначен для подписи программ.", "This certificate is not meant for code signing."));
            }
            // Корневой сертификат в подпись не кладут: проверяющий берёт его у себя.
            return new SigningCertificate(own, key, items.Cast<X509Certificate2>().Where(item => item != own && item.Subject != item.Issuer));
        }

        internal static X509Certificate2 Load(byte[] encoded)
        {
#if NETFRAMEWORK
            return new X509Certificate2(encoded);
#else
            return X509CertificateLoader.LoadCertificate(encoded);
#endif
        }
    }

    /// <summary>Ошибка, текст которой можно показать человеку.</summary>
    public class SigningException : Exception
    {
        public SigningException(string message) : base(message) { }
    }

    /// <summary>Сертификат закрыт другим паролем. Отдельный вид ошибки, чтобы не ругаться, пока пароль ещё вводят.</summary>
    public sealed class WrongPasswordException : SigningException
    {
        public WrongPasswordException(string message) : base(message) { }
    }

    /// <summary>Русский для тех, у кого русская Windows, английский для остальных.</summary>
    public static class Lang
    {
        public static bool Russian { get; set; } = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";

        public static string T(string russian, string english) => Russian ? russian : english;
    }
}
