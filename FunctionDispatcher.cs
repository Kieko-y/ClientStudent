using Microsoft.VisualBasic.ApplicationServices;
using Microsoft.VisualBasic.Devices;
using PCResourceManager;
using PCResourceManager.Models;
using PCResourceManager.Services;
using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ClientStudent
{
    public class FunctionDispatcher : IDisposable
    {
        private readonly SettingsRepository _repo;
        private readonly ProtectionService _protection;
        private readonly DiskScanner _scanner;
        private readonly CleanupService _cleanup;
        private readonly ResourceMonitor _monitor;

        public FunctionDispatcher(string dataFolder)
        {
            _repo = new SettingsRepository(dataFolder);
            _protection = new ProtectionService(_repo);
            _scanner = new DiskScanner(_protection);
            _cleanup = new CleanupService(_protection);
            _monitor = new ResourceMonitor();
        }

        public async Task ExecuteAsync(
            string user,
            NetworkStream stream,
            string function,
            string? path = null,
            bool toRecycle = true,
            CancellationToken ct = default)
        {
            string message = string.Empty;

            switch (function?.Trim().ToLowerInvariant())
            {
                case "whitelist": message = HandleWhitelist(path); break;
                case "scan": message = await HandleScanAsync(path, ct); break;
                case "cleanup": message = HandleCleanup(path, toRecycle, ct); break;
                case "top": message = await HandleTopAsync(path, ct); break;
                case "monitor": message = HandleMonitor(); break;
                default: message = $"JsonModuleDataException"; break;
            }

            
            var ex = new JsonExceptions                    
            {
                id = user.ToString(),
                message = message,
                time = DateTime.Now.ToString()
            };
            string json = JsonSerializer.Serialize(ex);
            await Program.WriterAsync(json, stream);
        }

        private string HandleWhitelist(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return "JsonActionDataException";

            if (_protection.IsProtected(path))
                return $"Уже защищён: {path}";

            _protection.Protect(path, isFolder: Directory.Exists(path));
            return $"Защищено: {path}";
        }

        private async Task<string> HandleScanAsync(string? path, CancellationToken ct)
        {
            var root = string.IsNullOrWhiteSpace(path) ? @"C:\Users" : path;
            var progress = new Progress<int>(p => Console.WriteLine($"Скан: {p}%"));

            ScanResult result = await _scanner.ScanAsync(root, progress, ct);
            _repo.SaveLastScan(result);

            return $"Просканировано: {root}, файлов: {result.Items.Count}, " +
                   $"всего: {result.TotalSizeBytes / 1024.0 / 1024:F1} МБ";
        }

        private string HandleCleanup(string? path, bool toRecycle, CancellationToken ct)
        {
            ScanResult? result = _repo.LoadLastScan();

            if (result == null || result.Items.Count == 0)
            {
                if (string.IsNullOrWhiteSpace(path))
                    return "JsonActionDataException";

                result = _scanner.ScanAsync(path, null!, ct).GetAwaiter().GetResult();
            }

            List<FileInfoModel> toDelete = result.Items
                .Where(f => f.Category == FileCategory.CanDelete)
                .ToList();

            if (toDelete.Count == 0)
                return "Нечего удалять: нет файлов с категорией «Можно удалить».";

            CleanupReport report = _cleanup.Delete(toDelete, toRecycle);
            return $"Удалено: {report.DeletedCount}, освобождено: {report.FreedBytes} байт";
        }

        private async Task<string> HandleTopAsync(string? path, CancellationToken ct)
        {
            var root = string.IsNullOrWhiteSpace(path) ? @"C:\Users" : path;
            ScanResult result = await _scanner.ScanAsync(root, null!, ct);

            var top = result.Items
                .GroupBy(f => Path.GetDirectoryName(f.FullPath) ?? root)
                .Select(g => new { Folder = g.Key, Size = g.Sum(x => x.SizeBytes) })
                .OrderByDescending(x => x.Size)
                .Take(20)
                .Select((x, i) => $"{i + 1}. {x.Folder} — {x.Size / 1024.0 / 1024:F1} МБ");

            return "Топ-20 папок:\n" + string.Join("\n", top);
        }

        private string HandleMonitor()
        {
            double cpu = _monitor.GetCpuUsage();
            var (used, total) = _monitor.GetRamUsage();
            var disks = _monitor.GetDisks();

            var diskLines = disks.Select(d =>
                $"  {d.Name} — свободно {d.AvailableFreeSpace / 1024.0 / 1024 / 1024:F1} / " +
                $"{d.TotalSize / 1024.0 / 1024 / 1024:F1} ГБ");

            return $"CPU: {cpu:F1}%\nRAM: {used:F1}/{total:F1} ГБ\nДиски:\n" +
                   string.Join("\n", diskLines);
        }

        public void Dispose() => _monitor.Dispose();
    }
}
