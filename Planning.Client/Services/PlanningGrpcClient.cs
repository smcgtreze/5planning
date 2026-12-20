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
            deadline: DateTime.UtcNow.AddSeconds(10));
        return await call.ResponseAsync;
    }

    public async Task<ListStopsResponse> ListStopsAsync()
    {
        using var call = _client.ListStopsAsync(new Empty(), deadline: CreateDeadline());
        return await call.ResponseAsync;
    }

    public async Task<Stop> CreateStopAsync(Stop stop)
    {
        using var call = _client.CreateStopAsync(stop, deadline: CreateDeadline());
        return await call.ResponseAsync;
    }

    public async Task<Stop> UpdateStopAsync(Stop stop)
    {
        using var call = _client.UpdateStopAsync(stop, deadline: CreateDeadline());
        return await call.ResponseAsync;
    }

    public async Task DeleteStopAsync(string id)
    {
        using var call = _client.DeleteStopAsync(new DeleteByIdRequest { Id = id }, deadline: CreateDeadline());
        await call.ResponseAsync;
    }

    public async Task<ListDriversResponse> ListDriversAsync()
    {
        using var call = _client.ListDriversAsync(new Empty(), deadline: CreateDeadline());
        return await call.ResponseAsync;
    }

    public async Task<Driver> CreateDriverAsync(Driver driver)
    {
        using var call = _client.CreateDriverAsync(driver, deadline: CreateDeadline());
        return await call.ResponseAsync;
    }

    public async Task<Driver> UpdateDriverAsync(Driver driver)
    {
        using var call = _client.UpdateDriverAsync(driver, deadline: CreateDeadline());
        return await call.ResponseAsync;
    }

    public async Task DeleteDriverAsync(string id)
    {
        using var call = _client.DeleteDriverAsync(new DeleteByIdRequest { Id = id }, deadline: CreateDeadline());
        await call.ResponseAsync;
    }

    public async Task<ListVehiclesResponse> ListVehiclesAsync()
    {
        using var call = _client.ListVehiclesAsync(new Empty(), deadline: CreateDeadline());
        return await call.ResponseAsync;
    }

    public async Task<Vehicle> CreateVehicleAsync(Vehicle vehicle)
    {
        using var call = _client.CreateVehicleAsync(vehicle, deadline: CreateDeadline());
        return await call.ResponseAsync;
    }

    public async Task<Vehicle> UpdateVehicleAsync(Vehicle vehicle)
    {
        using var call = _client.UpdateVehicleAsync(vehicle, deadline: CreateDeadline());
        return await call.ResponseAsync;
    }

    public async Task DeleteVehicleAsync(string id)
    {
        using var call = _client.DeleteVehicleAsync(new DeleteByIdRequest { Id = id }, deadline: CreateDeadline());
        await call.ResponseAsync;
    }

    public async Task<WeeklyPlan> GetWeeklyPlanAsync(string weekStartDate)
    {
        using var call = _client.GetWeeklyPlanAsync(
            new WeekRequest { WeekStartDate = weekStartDate },
            deadline: CreateDeadline());
        return await call.ResponseAsync;
    }

    public async Task<DailyFleetPlan> GetDailyFleetPlanAsync(string serviceDate)
    {
        using var call = _client.GetDailyFleetPlanAsync(
            new DayRequest { ServiceDate = serviceDate },
            deadline: CreateDeadline());
        return await call.ResponseAsync;
    }

    public async Task<PlanningAssignment> CreateAssignmentAsync(PlanningAssignment assignment)
    {
        using var call = _client.CreateAssignmentAsync(assignment, deadline: CreateDeadline());
        return await call.ResponseAsync;
    }

    public async Task<PlanningAssignment> UpdateAssignmentAsync(PlanningAssignment assignment)
    {
        using var call = _client.UpdateAssignmentAsync(assignment, deadline: CreateDeadline());
        return await call.ResponseAsync;
    }

    public async Task DeleteAssignmentAsync(string id)
    {
        using var call = _client.DeleteAssignmentAsync(
            new DeleteByIdRequest { Id = id },
            deadline: CreateDeadline());
        await call.ResponseAsync;
    }

    private static DateTime CreateDeadline() => DateTime.UtcNow.AddSeconds(10);

    public void Dispose()
    {
        _channel.Dispose();
    }
}
