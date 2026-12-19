using Google.Protobuf.WellKnownTypes;
using Grpc.Net.Client;
using Planning.Contracts;

namespace Planning.Client.Services;

internal sealed class PlanningGrpcClient : IDisposable
{
    private readonly GrpcChannel _channel;
    private readonly PlanningService.PlanningServiceClient _client;

    public PlanningGrpcClient(Uri serverAddress)
    {
        _channel = GrpcChannel.ForAddress(serverAddress);
        _client = new PlanningService.PlanningServiceClient(_channel);
    }

    public async Task<ServerInfo> GetServerInfoAsync()
    {
        using var call = _client.GetServerInfoAsync(
            new Empty(),
            deadline: DateTime.UtcNow.AddSeconds(3));
        return await call.ResponseAsync;
    }

    public void Dispose()
    {
        _channel.Dispose();
    }
}
