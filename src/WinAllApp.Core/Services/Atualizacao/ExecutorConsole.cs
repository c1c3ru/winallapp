using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WinAllApp.Core.Services.Atualizacao
{
    public sealed class ResultadoConsole
    {
        public ResultadoConsole(int codigo, string saida)
        {
            Codigo = codigo;
            Saida = saida ?? string.Empty;
        }

        public int Codigo { get; }
        public string Saida { get; }
    }

    /// <summary>Roda uma ferramenta de linha de comando e devolve o que ela escreveu (abstraído para os testes).</summary>
    public interface IExecutorConsole
    {
        Task<ResultadoConsole> ExecutarAsync(InstallCommand comando, TimeSpan timeout, CancellationToken cancelamento);
    }

    public sealed class ExecutorConsole : IExecutorConsole
    {
        public async Task<ResultadoConsole> ExecutarAsync(InstallCommand comando, TimeSpan timeout, CancellationToken cancelamento)
        {
            cancelamento.ThrowIfCancellationRequested();
            var info = ProcessRunner.CriarInfo(comando);
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardOutputEncoding = Encoding.UTF8; // o winget escreve em UTF-8 quando a saída é redirecionada
            info.StandardErrorEncoding = Encoding.UTF8;

            var saida = new StringBuilder();
            using (var processo = new Process { StartInfo = info, EnableRaisingEvents = true })
            {
                var fim = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                processo.OutputDataReceived += (s, e) => { if (e.Data != null) lock (saida) saida.AppendLine(e.Data); };
                processo.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (saida) saida.AppendLine(e.Data); };
                processo.Exited += (s, e) => fim.TrySetResult(true);
                processo.Start();
                processo.BeginOutputReadLine();
                processo.BeginErrorReadLine();

                using (var limite = CancellationTokenSource.CreateLinkedTokenSource(cancelamento))
                {
                    limite.CancelAfter(timeout);
                    if (await Task.WhenAny(fim.Task, Task.Delay(Timeout.Infinite, limite.Token)).ConfigureAwait(false) != fim.Task)
                    {
                        try { if (!processo.HasExited) processo.Kill(); }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { }
                        cancelamento.ThrowIfCancellationRequested();
                        throw new TimeoutException($"Sem resposta em {timeout.TotalMinutes:0.#} min.");
                    }
                }

                processo.WaitForExit(); // termina de ler a saída assíncrona
                lock (saida) return new ResultadoConsole(processo.ExitCode, saida.ToString());
            }
        }
    }
}
