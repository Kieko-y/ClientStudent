//ip - 48.102.49.100
//port - 7443
using InventoryModule;
using InventoryModule.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ReflectionIPAddress;
using Renci.SshNet;
using Renci.SshNet.Messages;
using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using static System.Net.Mime.MediaTypeNames;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace ClientStudent
{
    public class Program
    {

        public static IPAddress ip_address = IPAddress.Parse("192.168.50.225");//ИЗМЕНИТЬ
        static int port = 67;  //ИЗМЕНИТЬ
        public static string user = "user";
        static async Task Main(string[] args)
        {
            ////var services = new PublicAddressReflectionServices()
            ////    .AddService<IpifyService>()
            ////    .AddService<SeeIPService>()
            ////    .AddService<IP6MeService>();
            ////var user = await services.ReflectIPv4Async();

            ////    var host = Host.CreateDefaultBuilder(args)
            ////.UseWindowsService()
            ////.ConfigureServices(s => s.AddHostedService<AgentWorker>())
            ////.Build();

            ////    await host.RunAsync();                        // ← строка 6: запускаем
            while (true)
            {
                await ListenAsync();
            }
        }

        //Соединение и получение от сервера сервером
        public static async Task ListenAsync(/*CancellationToken ct*/ )
        {
            while (/*!ct.IsCancellationRequested*/ true)
            {
                try
                {

                    using var client = new TcpClient();
                    await client.ConnectAsync(ip_address, port);
                    using var stream = client.GetStream();
                    var buffer = new byte[8192];
                    try
                    {
                        while (true)
                        {
                            int read;
                            try { read = await stream.ReadAsync(buffer/*, ct*/); }
                            catch { break; }
                            if (read == 0) break;

                            var text = Encoding.UTF8.GetString(buffer, 0, read);

                            using var doc = JsonDocument.Parse(text); // принимает любой JSON
                            await (Task.Run(() => JsonUnPack(doc, stream)));
                        }
                    }
                    catch (JsonException)
                    {
                        var ex = new JsonExceptions
                        {
                            id = user.ToString(),
                            module = null,
                            message = "JsonException1",
                            time = DateTime.Now.ToString()
                        };
                        string json = JsonSerializer.Serialize(ex);
                        await WriterAsync(json, stream);
                    }
                }
                catch
                {
                    await Task.Delay(5000); // сервер недоступен / обрыв — ждём и переподключаемся
                }
            }
        }
        //Соединение и отправка на сервер
        public static async Task WriterAsync(string _json, NetworkStream stream)
        {
            var bytes = Encoding.UTF8.GetBytes(_json);
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();


        }
        public static async Task JsonUnPack(JsonDocument _json, NetworkStream stream) //распаковка json в обьект класса JsonGet
        {
            try
            {
                var cmd = JsonSerializer.Deserialize<JsonGet>(_json);
                if (cmd is null || string.IsNullOrWhiteSpace(cmd.Module))
                {
                    var ex = new JsonExceptions
                    {
                        id = user.ToString(),
                        module = null,
                        message = "JsonException2",
                        time = DateTime.Now.ToString()
                    };
                    string json = JsonSerializer.Serialize(ex);
                    await WriterAsync(json, stream);
                }
                else
                {

                    var ex = new JsonExceptions                     //ПРОВЕРКА
                    {
                        id = user.ToString(),
                        module = null,
                        message = "JsonGet",
                        time = DateTime.Now.ToString()
                    };
                    string json = JsonSerializer.Serialize(ex);
                    await WriterAsync(json, stream);
                    await Distribution(cmd, stream);
                }

            }
            catch (JsonException)
            {
                var ex = new JsonExceptions
                {
                    id = user.ToString(),
                    module = null,
                    message = "JsonException3",
                    time = DateTime.Now.ToString()
                };
                string json = JsonSerializer.Serialize(ex);
                await WriterAsync(json, stream);
            }
        }
        public static async Task Distribution(JsonGet command, NetworkStream stream)
        {
            switch (command.Module)
            {
                case "InventoryModule":
                    await CollectHardwareInfoAsync(stream, user);
                    break;
                case "PCResourceManager":
                    await PCResourceManager(stream, command.Action, command.Data);
                    break;
            }

        }

        public static async Task PCResourceManager(NetworkStream stream, string command, string? data)
        {
            string dataFolder = Path.Combine(AppContext.BaseDirectory, "Data");
            using var dispatcher = new FunctionDispatcher(dataFolder);
            await dispatcher.ExecuteAsync(user, stream, command, data);
        }

        public static async Task CollectHardwareInfoAsync(
                NetworkStream stream,
                string? user = null,
                double durationSeconds = 10,
                double intervalSeconds = 1,
                string? storageDirectory = null,
                CancellationToken ct = default)
        {
            // --- 1. Инициализация ---
            var settings = new ModuleSettings
            {
                StorageDirectory = storageDirectory ?? ModuleSettings.ResolveDefaultStorageDirectory()
            };
            await using var module = new InventoryModuleService();
            await module.InitializeAsync(settings);

            // --- 2. Запуск замера ---
            var info = await module.StartMeasurementAsync(new MeasurementRequest
            {
                DurationSeconds = durationSeconds,
                IntervalSeconds = intervalSeconds,
                IncludeHardware = true,
                IncludeSoftware = false,
                DetectEvents = false
            });

            // --- 3. Ожидание завершения ---
            MeasurementDetails? details = null;
            var deadline = DateTime.UtcNow.AddSeconds(durationSeconds + 120);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                details = await module.GetMeasurementAsync(info.Id);
                if (details is not null && details.Info.Status != MeasurementStatus.Running)
                    break;
                await Task.Delay(500, ct);
            }

            string message;

            if (details is null ||
                details.Info.Status != MeasurementStatus.Completed ||
                details.Result?.Hardware is null)
            {
                try { await module.CancelMeasurementAsync(info.Id); } catch { }
                message = $"Замер не завершён. Статус: {details?.Info.Status}, ошибка: {details?.Info.Error}";
            }
            else
            {
                // --- 4. Всё железо в одну строку через ';' ---
                var parts = new List<string>();

                string DumpSection(string name, object? section)
                {
                    var sb = new StringBuilder();
                    sb.Append(name).Append(':');

                    if (section is null)
                    {
                        sb.Append("null");
                        return sb.ToString();
                    }

                    var t = section.GetType();
                    var availableProp = t.GetProperty("Available");
                    var noteProp = t.GetProperty("Note");
                    var itemsProp = t.GetProperty("Items");

                    if (availableProp is not null && itemsProp is not null)
                    {
                        sb.Append($"Available={availableProp.GetValue(section)}");

                        if (noteProp?.GetValue(section) is string note && !string.IsNullOrEmpty(note))
                            sb.Append($",Note={note}");

                        if (itemsProp.GetValue(section) is IEnumerable items)
                        {
                            int idx = 0;
                            foreach (var item in items)
                            {
                                idx++;
                                sb.Append($",[{idx}]");
                                if (item is null) { sb.Append("null"); continue; }

                                var props = new List<string>();
                                foreach (var p in item.GetType().GetProperties())
                                {
                                    if (p.GetIndexParameters().Length > 0) continue;
                                    try { props.Add($"{p.Name}={p.GetValue(item) ?? "null"}"); }
                                    catch (TargetParameterCountException) { props.Add($"{p.Name}=error"); }
                                }
                                sb.Append(string.Join(",", props));
                            }
                            if (idx == 0) sb.Append(",none");
                        }
                    }
                    else
                    {
                        var props = new List<string>();
                        foreach (var p in t.GetProperties())
                        {
                            if (p.GetIndexParameters().Length > 0) continue;
                            try { props.Add($"{p.Name}={p.GetValue(section) ?? "null"}"); }
                            catch (TargetParameterCountException) { props.Add($"{p.Name}=error"); }
                        }
                        sb.Append(string.Join(",", props));
                    }

                    return sb.ToString();
                }

                var hw = details.Result.Hardware;
                foreach (var prop in hw.GetType().GetProperties())
                {
                    if (prop.GetIndexParameters().Length > 0) continue;
                    try { parts.Add(DumpSection(prop.Name, prop.GetValue(hw))); }
                    catch (TargetParameterCountException) { parts.Add($"{prop.Name}=error"); }
                }

                message = string.Join(";", parts);
            }

            // --- 5. Упаковка в JSON и отправка ---
            var payload = new JsonExceptions
            {
                id = user,
                module = "InventoryModule",
                message = message,
                time = DateTime.Now.ToString()
            };

            var json = JsonSerializer.Serialize(payload);

            await WriterAsync(json, stream);

        }
    }
}