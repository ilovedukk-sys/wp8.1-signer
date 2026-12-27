using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Wp81Signer.Core
{
    /// <summary>
    /// Подпись Authenticode (PKCS #7) в том виде, в каком её делает signtool. SignedCms не подходит:
    /// чужое содержимое он заворачивает в OCTET STRING, а Windows ждёт его без обёртки.
    /// </summary>
    static class Cms
    {
        public const string IndirectData = "1.3.6.1.4.1.311.2.1.4";
        const string SignedData = "1.2.840.113549.1.7.2";
        const string ContentType = "1.2.840.113549.1.9.3";
        const string MessageDigest = "1.2.840.113549.1.9.4";
        const string RsaEncryption = "1.2.840.113549.1.1.1";
        const string OpusInfo = "1.3.6.1.4.1.311.2.1.12";
        const string StatementType = "1.3.6.1.4.1.311.2.1.11";
        const string IndividualSigning = "1.3.6.1.4.1.311.2.1.21";

        public static byte[] HashAlgorithm(HashKind hash) => Der.Sequence(Der.Oid(hash.Oid), Der.Null);

        public static byte[] Sign(string contentType, byte[] content, SigningCertificate signer, HashKind hash)
        {
            byte[] attributes = Der.Set(
                Attribute(OpusInfo, Der.Sequence()),
                Attribute(ContentType, Der.Oid(contentType)),
                Attribute(StatementType, Der.Sequence(Der.Oid(IndividualSigning))),
                // Хэш берётся от содержимого без внешнего заголовка.
                Attribute(MessageDigest, Der.Octets(hash.Compute(DerNode.Parse(content).Value))));
            byte[] signature = signer.Key.SignData(attributes, hash.Name, RSASignaturePadding.Pkcs1);

            byte[] stored = (byte[])attributes.Clone();
            stored[0] = 0xA0; // Подписывается SET, а хранится [0] с тем же содержимым.
            var certificate = new CertificateFields(signer.Certificate.RawData);
            byte[] signerInfo = Der.Sequence(
                Der.Integer(1),
                Der.Sequence(certificate.Issuer, certificate.Serial),
                HashAlgorithm(hash),
                stored,
                Der.Sequence(Der.Oid(RsaEncryption), Der.Null),
                Der.Octets(signature));
            return Der.Sequence(Der.Oid(SignedData), Der.Explicit0(Der.Sequence(
                Der.Integer(1),
                Der.Set(HashAlgorithm(hash)),
                Der.Sequence(Der.Oid(contentType), Der.Explicit0(content)),
                Der.Tlv(0xA0, signer.All.Select(item => item.RawData).ToArray()),
                Der.Set(signerInfo))));
        }

        /// <summary>Читает подпись и проверяет, что она сделана ключом сертификата и относится к своему содержимому.</summary>
        public static bool TryOpen(byte[] encoded, out byte[] content, out X509Certificate2? certificate)
        {
            content = new byte[0];
            certificate = null;
            try
            {
                DerNode[] body = DerNode.Parse(encoded)[1][0].Children();
                content = body[2][1][0].Raw;
                DerNode[] signer = body[body.Length - 1][0].Children();
                byte[] issuerAndSerial = signer[1].Raw;
                foreach (DerNode item in body.First(node => node.Tag == 0xA0).Children())
                {
                    var fields = new CertificateFields(item.Raw);
                    if (Bytes.Same(Der.Sequence(fields.Issuer, fields.Serial), issuerAndSerial)) certificate = Certificates.Load(item.Raw);
                }
                if (certificate == null) return false;

                HashKind hash = HashKind.FromOid(signer[2][0].Raw);
                byte[] attributes = signer[3].Raw;
                attributes[0] = 0x31;
                byte[] digest = signer[3].Children().First(item => Bytes.Same(item[0].Raw, Der.Oid(MessageDigest)))[1][0].Value;
                if (!Bytes.Same(digest, hash.Compute(DerNode.Parse(content).Value))) return false;
                using (RSA? key = certificate.GetRSAPublicKey())
                {
                    return key != null && key.VerifyData(attributes, signer[5].Value, hash.Name, RSASignaturePadding.Pkcs1);
                }
            }
            catch (Exception error) when (error is InvalidDataException || error is InvalidOperationException || error is CryptographicException || error is IndexOutOfRangeException)
            {
                return false;
            }
        }

        static byte[] Attribute(string oid, byte[] value) => Der.Sequence(Der.Oid(oid), Der.Set(value));

        sealed class CertificateFields
        {
            public CertificateFields(byte[] encoded)
            {
                DerNode[] fields = DerNode.Parse(encoded)[0].Children();
                int at = fields[0].Tag == 0xA0 ? 1 : 0; // У версии 1 поля «версия» нет.
                Serial = fields[at].Raw;
                Issuer = fields[at + 2].Raw;
            }

            public byte[] Serial { get; }
            public byte[] Issuer { get; }
        }
    }

    /// <summary>Алгоритм хэша. В подписи пакета он обязан совпадать с тем, которым считаны его блоки.</summary>
    sealed class HashKind
    {
        /// <summary>Только для .xap: инструменты Windows Phone 8 подписывают их так, и телефоны того времени ждут именно этого.</summary>
        public static readonly HashKind Sha1 = new HashKind(HashAlgorithmName.SHA1, "1.3.14.3.2.26", "", 20);
        public static readonly HashKind Sha256 = new HashKind(HashAlgorithmName.SHA256, "2.16.840.1.101.3.4.2.1", "http://www.w3.org/2001/04/xmlenc#sha256", 32);
        static readonly HashKind[] All =
        {
            Sha256,
            new HashKind(HashAlgorithmName.SHA384, "2.16.840.1.101.3.4.2.2", "http://www.w3.org/2001/04/xmldsig-more#sha384", 48),
            new HashKind(HashAlgorithmName.SHA512, "2.16.840.1.101.3.4.2.3", "http://www.w3.org/2001/04/xmlenc#sha512", 64),
        };

        HashKind(HashAlgorithmName name, string oid, string uri, int size)
        {
            Name = name;
            Oid = oid;
            Uri = uri;
            Size = size;
        }

        public HashAlgorithmName Name { get; }
        public string Oid { get; }
        public string Uri { get; }
        public int Size { get; }

        public static HashKind? FromUri(string? uri) => All.FirstOrDefault(item => item.Uri == uri);

        public static HashKind FromOid(byte[] oid) => All.Concat(new[] { Sha1 }).FirstOrDefault(item => Bytes.Same(Der.Oid(item.Oid), oid)) ?? throw new InvalidDataException("OID");

        public IncrementalHash Start() => IncrementalHash.CreateHash(Name);

        public byte[] Compute(byte[] data) => Compute(data, 0, data.Length);

        public byte[] Compute(byte[] data, int start, int length)
        {
            using (IncrementalHash hash = Start())
            {
                hash.AppendData(data, start, length);
                return hash.GetHashAndReset();
            }
        }
    }
}
