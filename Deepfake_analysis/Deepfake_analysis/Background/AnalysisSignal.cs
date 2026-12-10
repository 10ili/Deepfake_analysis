using System.Threading.Channels;

namespace Deepfake_analysis.Background
{
    /// <summary>
    /// Сигнал «появилась работа» для фоновой службы <see cref="AnalysisWorker"/>.
    /// Сама очередь — таблица анализов в базе: она общая для всех копий сервера и переживает перезапуск.
    /// Сигнал лишь будит обработчик этой же копии сразу, не дожидаясь очередной проверки базы.
    /// </summary>
    public sealed class AnalysisSignal
    {
        // Ёмкость 1: сколько бы анализов ни добавили, хватит одного «есть работа» — обработчик заберёт из базы все.
        private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

        public void Notify() => _channel.Writer.TryWrite(true);

        /// <summary>Ждёт сигнала, но не дольше <paramref name="timeout"/>.</summary>
        public async Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            try
            {
                await _channel.Reader.ReadAsync(timeoutSource.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Время ожидания вышло — это нормально: обработчик просто проверит базу.
            }
        }
    }
}
