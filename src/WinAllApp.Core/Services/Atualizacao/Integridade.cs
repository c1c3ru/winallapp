using System;
using System.IO;
using System.Security.Cryptography;

namespace WinAllApp.Core.Services.Atualizacao
{
    public static class Integridade
    {
        /// <summary>SHA-256 do arquivo em hexadecimal minúsculo.</summary>
        public static string Sha256(string arquivo)
        {
            using (var sha = SHA256.Create())
            using (var fluxo = new FileStream(arquivo, FileMode.Open, FileAccess.Read, FileShare.Read))
                return BitConverter.ToString(sha.ComputeHash(fluxo)).Replace("-", string.Empty).ToLowerInvariant();
        }

        /// <summary>Apaga sem reclamar (arquivo temporário, em uso ou já removido).</summary>
        public static void ApagarSePossivel(string arquivo)
        {
            try { if (File.Exists(arquivo)) File.Delete(arquivo); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
