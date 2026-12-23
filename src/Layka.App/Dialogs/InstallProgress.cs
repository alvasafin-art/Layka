using Layka.IO;

namespace Layka.App.Dialogs;

// Known files share one byte counter. Python package resolution has no reliable byte
// total in advance, so count the installation phases separately from the download.
internal sealed class InstallProgress(IProgress<TransferProgress> observer, long knownBytes, int count)
{
    private long completed;
    private int index;
    internal IProgress<TransferProgress> Next(long? size)
    {
        var step = ++index;
        long offset = completed;
        completed += size ?? 0;
        return new Part(observer, step, count, offset, knownBytes, size);
    }

    private sealed class Part(IProgress<TransferProgress> observer, int index, int count,
        long offset, long total, long? size) : IProgress<TransferProgress>
    {
        private long high;
        public void Report(TransferProgress value)
        {
            var name = Locale.Message(value.Stage);
            var label = count > 1 ? $"{index}/{count} · {name}" : name;
            if (size == null)
            {
                // Variable-size dependencies have their own transfer meter, clearly labelled.
                var prefix = Locale.Language == "ru" ? "Зависимости" : "Dependencies";
                observer.Report(value with { Stage = $"{prefix} · {label}" });
                return;
            }
            high = Math.Max(high, Math.Clamp(value.Bytes, 0, size.Value));
            observer.Report(new(label, offset + high, total, value.Measuring));
        }
    }

    internal static string Summary(long bytes, bool dependencies)
    {
        bool ru = Locale.Language == "ru";
        string amount = bytes >= 1000000000 ? $"{bytes / 1e9:0.##} " + (ru ? "ГБ" : "GB") :
            $"{Math.Ceiling(bytes / 1e6)} " + (ru ? "МБ" : "MB");
        if (!dependencies) return (ru ? "Всего к загрузке · " : "Total download · ") + amount;
        return (bytes > 0 ? (ru ? "Файлы · " : "Files · ") + amount + ". " : "") +
            (ru ? "Среда выполнения и зависимости в оценку не входят. Их размер уточнится при установке."
                : "Runtime dependencies are outside this estimate. Their sizes are determined during installation.");
    }
}
