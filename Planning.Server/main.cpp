#include <algorithm>
#include <cctype>
#include <iostream>
#include <map>
#include <mutex>
#include <string>

#include <grpcpp/grpcpp.h>

#include "planning.grpc.pb.h"

namespace {

bool IsBlank(const std::string& value)
{
    return std::all_of(value.begin(), value.end(), [](unsigned char character) {
        return std::isspace(character) != 0;
    });
}

std::string NormalizedCode(const std::string& value)
{
    std::string result = value;
    std::transform(result.begin(), result.end(), result.begin(), [](unsigned char character) {
        return static_cast<char>(std::tolower(character));
    });
    return result;
}

class PlanningService final : public planning::v1::PlanningService::Service
{
public:
    grpc::Status GetServerInfo(
        grpc::ServerContext*,
        const google::protobuf::Empty*,
        planning::v1::ServerInfo* response) override
    {
        response->set_name("Planning C++ gRPC Server");
        response->set_version("0.2.0");
        return grpc::Status::OK;
    }

    grpc::Status ListStops(
        grpc::ServerContext*,
        const google::protobuf::Empty*,
        planning::v1::ListStopsResponse* response) override
    {
        std::lock_guard<std::mutex> lock(mutex_);
        for (const auto& [id, stop] : stops_)
            *response->add_stops() = stop;
        return grpc::Status::OK;
    }

    grpc::Status CreateStop(
        grpc::ServerContext*,
        const planning::v1::Stop* request,
        planning::v1::Stop* response) override
    {
        if (IsBlank(request->code()) || IsBlank(request->name()))
            return InvalidArgument("Stop code and name are required.");

        std::lock_guard<std::mutex> lock(mutex_);
        if (HasDuplicateCode(stops_, request->code()))
            return AlreadyExists("A stop with this code already exists.");

        *response = *request;
        response->set_id(NextId("stop"));
        stops_.emplace(response->id(), *response);
        return grpc::Status::OK;
    }

    grpc::Status UpdateStop(
        grpc::ServerContext*,
        const planning::v1::Stop* request,
        planning::v1::Stop* response) override
    {
        if (request->id().empty() || IsBlank(request->code()) || IsBlank(request->name()))
            return InvalidArgument("Stop ID, code, and name are required.");

        std::lock_guard<std::mutex> lock(mutex_);
        auto current = stops_.find(request->id());
        if (current == stops_.end())
            return NotFound("Stop was not found.");
        if (HasDuplicateCode(stops_, request->code(), request->id()))
            return AlreadyExists("A stop with this code already exists.");

        current->second = *request;
        *response = current->second;
        return grpc::Status::OK;
    }

    grpc::Status DeleteStop(
        grpc::ServerContext*,
        const planning::v1::DeleteByIdRequest* request,
        google::protobuf::Empty*) override
    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (stops_.erase(request->id()) == 0)
            return NotFound("Stop was not found.");
        return grpc::Status::OK;
    }

    grpc::Status ListDrivers(
        grpc::ServerContext*,
        const google::protobuf::Empty*,
        planning::v1::ListDriversResponse* response) override
    {
        std::lock_guard<std::mutex> lock(mutex_);
        for (const auto& [id, driver] : drivers_)
            *response->add_drivers() = driver;
        return grpc::Status::OK;
    }

    grpc::Status CreateDriver(
        grpc::ServerContext*,
        const planning::v1::Driver* request,
        planning::v1::Driver* response) override
    {
        if (IsBlank(request->code()) || IsBlank(request->name()))
            return InvalidArgument("Driver code and name are required.");

        std::lock_guard<std::mutex> lock(mutex_);
        if (HasDuplicateCode(drivers_, request->code()))
            return AlreadyExists("A driver with this code already exists.");

        *response = *request;
        response->set_id(NextId("driver"));
        drivers_.emplace(response->id(), *response);
        return grpc::Status::OK;
    }

    grpc::Status UpdateDriver(
        grpc::ServerContext*,
        const planning::v1::Driver* request,
        planning::v1::Driver* response) override
    {
        if (request->id().empty() || IsBlank(request->code()) || IsBlank(request->name()))
            return InvalidArgument("Driver ID, code, and name are required.");

        std::lock_guard<std::mutex> lock(mutex_);
        auto current = drivers_.find(request->id());
        if (current == drivers_.end())
            return NotFound("Driver was not found.");
        if (HasDuplicateCode(drivers_, request->code(), request->id()))
            return AlreadyExists("A driver with this code already exists.");

        current->second = *request;
        *response = current->second;
        return grpc::Status::OK;
    }

    grpc::Status DeleteDriver(
        grpc::ServerContext*,
        const planning::v1::DeleteByIdRequest* request,
        google::protobuf::Empty*) override
    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (drivers_.erase(request->id()) == 0)
            return NotFound("Driver was not found.");
        return grpc::Status::OK;
    }

    grpc::Status ListVehicles(
        grpc::ServerContext*,
        const google::protobuf::Empty*,
        planning::v1::ListVehiclesResponse* response) override
    {
        std::lock_guard<std::mutex> lock(mutex_);
        for (const auto& [id, vehicle] : vehicles_)
            *response->add_vehicles() = vehicle;
        return grpc::Status::OK;
    }

    grpc::Status CreateVehicle(
        grpc::ServerContext*,
        const planning::v1::Vehicle* request,
        planning::v1::Vehicle* response) override
    {
        if (IsBlank(request->code()) || IsBlank(request->description()))
            return InvalidArgument("Vehicle code and description are required.");

        std::lock_guard<std::mutex> lock(mutex_);
        if (HasDuplicateCode(vehicles_, request->code()))
            return AlreadyExists("A vehicle with this code already exists.");

        *response = *request;
        response->set_id(NextId("vehicle"));
        vehicles_.emplace(response->id(), *response);
        return grpc::Status::OK;
    }

    grpc::Status UpdateVehicle(
        grpc::ServerContext*,
        const planning::v1::Vehicle* request,
        planning::v1::Vehicle* response) override
    {
        if (request->id().empty() || IsBlank(request->code()) || IsBlank(request->description()))
            return InvalidArgument("Vehicle ID, code, and description are required.");

        std::lock_guard<std::mutex> lock(mutex_);
        auto current = vehicles_.find(request->id());
        if (current == vehicles_.end())
            return NotFound("Vehicle was not found.");
        if (HasDuplicateCode(vehicles_, request->code(), request->id()))
            return AlreadyExists("A vehicle with this code already exists.");

        current->second = *request;
        *response = current->second;
        return grpc::Status::OK;
    }

    grpc::Status DeleteVehicle(
        grpc::ServerContext*,
        const planning::v1::DeleteByIdRequest* request,
        google::protobuf::Empty*) override
    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (vehicles_.erase(request->id()) == 0)
            return NotFound("Vehicle was not found.");
        return grpc::Status::OK;
    }

private:
    static grpc::Status InvalidArgument(const std::string& message)
    {
        return {grpc::StatusCode::INVALID_ARGUMENT, message};
    }

    static grpc::Status AlreadyExists(const std::string& message)
    {
        return {grpc::StatusCode::ALREADY_EXISTS, message};
    }

    static grpc::Status NotFound(const std::string& message)
    {
        return {grpc::StatusCode::NOT_FOUND, message};
    }

    std::string NextId(const std::string& prefix)
    {
        return prefix + "-" + std::to_string(++next_id_);
    }

    template <typename EntityMap>
    static bool HasDuplicateCode(
        const EntityMap& entities,
        const std::string& code,
        const std::string& excluded_id = {})
    {
        const auto normalized = NormalizedCode(code);
        for (const auto& [id, entity] : entities)
        {
            if (id != excluded_id && NormalizedCode(entity.code()) == normalized)
                return true;
        }
        return false;
    }

    std::mutex mutex_;
    std::size_t next_id_ = 0;
    std::map<std::string, planning::v1::Stop> stops_;
    std::map<std::string, planning::v1::Driver> drivers_;
    std::map<std::string, planning::v1::Vehicle> vehicles_;
};

} // namespace

int main(int argc, char** argv)
{
    const std::string port = argc > 1 ? argv[1] : "50052";
    const std::string address = "127.0.0.1:" + port;
    PlanningService service;
    grpc::ServerBuilder builder;
    builder.AddListeningPort(address, grpc::InsecureServerCredentials());
    builder.RegisterService(&service);
    auto server = builder.BuildAndStart();
    if (!server)
    {
        std::cerr << "Failed to start gRPC server at " << address << '\n';
        return 1;
    }

    std::cout << "C++ gRPC server listening on " << address << std::endl;
    server->Wait();
    return 0;
}
