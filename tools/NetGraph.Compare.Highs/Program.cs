using System.Text.Json;
using NetGraph.Compare.Common;
using NetGraph.Oracle;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: NetGraph.Compare.Highs <request.json> <response.json>");
    return 2;
}

MipBenchResponse response;
try
{
    var request = JsonSerializer.Deserialize<MipBenchRequest>(
        File.ReadAllText(args[0]), MipBenchJson.Options)
        ?? throw new InvalidOperationException("Не удалось прочитать запрос worker'а.");

    response = MipBenchWorker.Execute(request, static r => r.Backend switch
    {
        "highs-native" => new HighsMipBackend(),
        _ => throw new InvalidOperationException($"HiGHS worker не поддерживает backend '{r.Backend}'.")
    });
}
catch (Exception ex)
{
    response = new MipBenchResponse { Error = $"{ex.GetType().Name}: {ex.Message}" };
}

File.WriteAllText(args[1], JsonSerializer.Serialize(response, MipBenchJson.Options));
return response.Error is null ? 0 : 1;
