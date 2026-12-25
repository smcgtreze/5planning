#include <algorithm>
#include <cctype>
#include <iostream>
#include <iomanip>
#include <map>
#include <mutex>
#include <sstream>
#include <string>
#include <ctime>

#include <grpcpp/grpcpp.h>

#include "planning.grpc.pb.h"
#include "schedule_validation.h"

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

bool ParseIsoDate(const std::string& value, std::tm& result)
{
    if (value.size() != 10 || value[4] != '-' || value[7] != '-')
        return false;

    for (std::size_t i : {0, 1, 2, 3, 5, 6, 8, 9})
    {
        if (!std::isdigit(static_cast<unsigned char>(value[i])))
            return false;
    }

    std::tm parsed{};
    parsed.tm_year = std::stoi(value.substr(0, 4)) - 1900;
    parsed.tm_mon = std::stoi(value.substr(5, 2)) - 1;
    parsed.tm_mday = std::stoi(value.substr(8, 2));
    std::mktime(&parsed);
    if (parsed.tm_year != std::stoi(value.substr(0, 4)) - 1900 ||
        parsed.tm_mon != std::stoi(value.substr(5, 2)) - 1 ||
        parsed.tm_mday != std::stoi(value.substr(8, 2)))
        return false;

    result = parsed;
    return true;
}

bool ParseLocalDateTime(const std::string& value, std::tm& result)
{
    if (value.size() != 16 || value[10] != 'T' ||
        value[13] != ':' || value[4] != '-' || value[7] != '-')
        return false;

    std::string date = value.substr(0, 10);
    if (!ParseIsoDate(date, result))
        return false;

    for (std::size_t i : {11, 12, 14, 15})
    {
        if (!std::isdigit(static_cast<unsigned char>(value[i])))
            return false;
    }

    result.tm_hour = std::stoi(value.substr(11, 2));
    result.tm_min = std::stoi(value.substr(14, 2));
    result.tm_sec = 0;
    if (result.tm_hour > 23 || result.tm_min > 59)
        return false;
    return true;
}

std::time_t LocalDateTimeSeconds(const std::string& value)
{
    std::tm parsed{};
    if (!ParseLocalDateTime(value, parsed))
        return -1;
    return std::mktime(&parsed);
}

std::string FormatIsoDate(const std::tm& value)
{
    std::ostringstream output;
    output << std::setfill('0') << std::setw(4) << (value.tm_year + 1900)
           << '-' << std::setw(2) << (value.tm_mon + 1)
           << '-' << std::setw(2) << value.tm_mday;
    return output.str();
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
        if (auto validation = ValidateUnavailability(*request); !validation.ok())
            return validation;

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
        if (auto validation = ValidateUnavailability(*request); !validation.ok())
            return validation;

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
        for (auto assignment = assignments_.begin(); assignment != assignments_.end(); )
        {
            if (assignment->second.driver_id() == request->id())
                assignment = assignments_.erase(assignment);
            else
                ++assignment;
        }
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
        for (auto assignment = assignments_.begin(); assignment != assignments_.end(); )
        {
            if (assignment->second.vehicle_id() == request->id())
                assignment = assignments_.erase(assignment);
            else
                ++assignment;
        }
        return grpc::Status::OK;
    }

    grpc::Status GetWeeklyPlan(
        grpc::ServerContext*,
        const planning::v1::WeekRequest* request,
        planning::v1::WeeklyPlan* response) override
    {
        std::tm week_start{};
        if (!ParseIsoDate(request->week_start_date(), week_start))
            return InvalidArgument("Week start date must use YYYY-MM-DD.");

        std::lock_guard<std::mutex> lock(mutex_);
        for (const auto& [driver_id, driver] : drivers_)
        {
            auto* weekly_driver = response->add_drivers();
            *weekly_driver->mutable_driver() = driver;
            for (const auto& [assignment_id, assignment] : assignments_)
            {
                if (assignment.driver_id() != driver_id)
                    continue;
                std::tm assignment_date{};
                if (!ParseIsoDate(assignment.service_date(), assignment_date))
                    continue;
                const auto week_seconds = std::difftime(std::mktime(&assignment_date), std::mktime(&week_start));
                if (week_seconds >= 0 && week_seconds < 7 * 24 * 60 * 60)
                    *weekly_driver->add_assignments() = assignment;
            }
        }
        return grpc::Status::OK;
    }

    grpc::Status GetDailyFleetPlan(
        grpc::ServerContext*,
        const planning::v1::DayRequest* request,
        planning::v1::DailyFleetPlan* response) override
    {
        std::tm service_date{};
        if (!ParseIsoDate(request->service_date(), service_date))
            return InvalidArgument("Service date must use YYYY-MM-DD.");

        std::lock_guard<std::mutex> lock(mutex_);
        for (const auto& [id, assignment] : assignments_)
        {
            const auto day_start = std::mktime(&service_date);
            std::tm day_end_tm = service_date;
            day_end_tm.tm_mday += 1;
            const auto day_end = std::mktime(&day_end_tm);
            std::time_t assignment_start = -1;
            std::time_t assignment_end = -1;
            if (!assignment.start_time().empty() || !assignment.end_time().empty())
            {
                assignment_start = LocalDateTimeSeconds(assignment.start_time());
                assignment_end = LocalDateTimeSeconds(assignment.end_time());
                if (assignment_start < 0 || assignment_end < 0 ||
                    assignment_end <= assignment_start ||
                    assignment_end <= day_start ||
                    assignment_start >= day_end)
                    continue;
            }
            else if (assignment.service_date() != request->service_date())
                continue;

            auto* fleet_assignment = response->add_assignments();
            *fleet_assignment->mutable_assignment() = assignment;
            const auto driver = drivers_.find(assignment.driver_id());
            if (driver != drivers_.end())
                *fleet_assignment->mutable_driver() = driver->second;
            const auto vehicle = vehicles_.find(assignment.vehicle_id());
            if (vehicle != vehicles_.end())
                *fleet_assignment->mutable_vehicle() = vehicle->second;

            if (vehicle != vehicles_.end())
            {
                const int capacity = vehicle->second.seated_places() +
                    vehicle->second.standing_places();
                for (const auto& load : assignment.passenger_loads())
                {
                    const auto load_start = LocalDateTimeSeconds(load.start_time());
                    const auto load_end = LocalDateTimeSeconds(load.end_time());
                    if (load.passengers() <= capacity)
                        continue;
                    if (load_start >= 0 && load_end >= 0 &&
                        (load_end <= day_start || load_start >= day_end))
                        continue;

                    auto* conflict = response->add_capacity_conflicts();
                    conflict->set_assignment_id(assignment.id());
                    conflict->set_description(
                        "Passenger load " + std::to_string(load.passengers()) +
                        " exceeds " + vehicle->second.code() + " capacity " +
                        std::to_string(capacity) +
                        (load.start_time().empty() ? "." : " at " + load.start_time() + "."));
                }
            }
        }
        return grpc::Status::OK;
    }

    grpc::Status CreateAssignment(
        grpc::ServerContext*,
        const planning::v1::PlanningAssignment* request,
        planning::v1::PlanningAssignment* response) override
    {
        std::lock_guard<std::mutex> lock(mutex_);
        const auto validation = ValidateAssignment(*request, {});
        if (!validation.ok())
            return validation;

        *response = *request;
        response->set_id(NextId("assignment"));
        assignments_.emplace(response->id(), *response);
        return grpc::Status::OK;
    }

    grpc::Status UpdateAssignment(
        grpc::ServerContext*,
        const planning::v1::PlanningAssignment* request,
        planning::v1::PlanningAssignment* response) override
    {
        if (request->id().empty())
            return InvalidArgument("Assignment ID is required.");

        std::lock_guard<std::mutex> lock(mutex_);
        auto current = assignments_.find(request->id());
        if (current == assignments_.end())
            return NotFound("Assignment was not found.");

        const auto validation = ValidateAssignment(*request, request->id());
        if (!validation.ok())
            return validation;

        current->second = *request;
        *response = current->second;
        return grpc::Status::OK;
    }

    grpc::Status DeleteAssignment(
        grpc::ServerContext*,
        const planning::v1::DeleteByIdRequest* request,
        google::protobuf::Empty*) override
    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (assignments_.erase(request->id()) == 0)
            return NotFound("Assignment was not found.");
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

    grpc::Status ValidateUnavailability(const planning::v1::Driver& driver)
    {
        for (const auto& event : driver.unavailability_events())
        {
            std::tm start{};
            std::tm end{};
            if (!ParseIsoDate(event.start_date(), start) ||
                !ParseIsoDate(event.end_date(), end))
                return InvalidArgument("Unavailability dates must use YYYY-MM-DD.");
            if (event.end_date() < event.start_date())
                return InvalidArgument("Unavailability end date cannot be before start date.");
        }
        return grpc::Status::OK;
    }

    grpc::Status ValidateAssignment(
        const planning::v1::PlanningAssignment& assignment,
        const std::string& excluded_id)
    {
        if (assignment.driver_id().empty())
            return InvalidArgument("A driver is required.");
        if (assignment.vehicle_id().empty())
            return InvalidArgument("A vehicle is required.");
        std::tm service_date{};
        if (!ParseIsoDate(assignment.service_date(), service_date))
            return InvalidArgument("Service date must use YYYY-MM-DD.");

        const auto driver = drivers_.find(assignment.driver_id());
        if (driver == drivers_.end())
            return NotFound("Driver was not found.");
        if (vehicles_.find(assignment.vehicle_id()) == vehicles_.end())
            return NotFound("Vehicle was not found.");

        const bool has_schedule = !assignment.start_time().empty() ||
            !assignment.end_time().empty();
        std::time_t assignment_start = -1;
        std::time_t assignment_end = -1;
        if (has_schedule)
        {
            if (assignment.start_time().empty() || assignment.end_time().empty())
                return InvalidArgument("Schedule start and end times are both required.");
            if (IsBlank(assignment.timezone()))
                return InvalidArgument("A schedule time zone is required.");
            assignment_start = LocalDateTimeSeconds(assignment.start_time());
            assignment_end = LocalDateTimeSeconds(assignment.end_time());
            if (assignment_start < 0 || assignment_end < 0)
                return InvalidArgument("Schedule times must use YYYY-MM-DDTHH:mm.");
            if (assignment_end <= assignment_start)
                return InvalidArgument("Schedule end time must be after start time.");
        }
        else
        {
            assignment_start = std::mktime(&service_date);
            std::tm next_day = service_date;
            next_day.tm_mday += 1;
            assignment_end = std::mktime(&next_day);
        }

        for (const auto& event : driver->second.unavailability_events())
        {
            if (assignment.service_date() >= event.start_date() &&
                assignment.service_date() <= event.end_date())
                return InvalidArgument(
                    "Driver is unavailable for this date: " +
                    (event.description().empty() ? "unavailable" : event.description()));
        }

        for (const auto& stop : assignment.stops())
        {
            if (!stop.stop_id().empty() && stops_.find(stop.stop_id()) == stops_.end())
                return NotFound("Scheduled stop was not found.");
            const auto arrival = LocalDateTimeSeconds(stop.arrival_time());
            const auto departure = LocalDateTimeSeconds(stop.departure_time());
            if (arrival < 0 || departure < 0)
                return InvalidArgument("Stop times must use YYYY-MM-DDTHH:mm.");
            if (departure < arrival)
                return InvalidArgument("Stop departure cannot be before arrival.");
            if (arrival < assignment_start || departure > assignment_end)
                return InvalidArgument("Stop times must fall within the assignment schedule.");
        }

        for (const auto& interruption : assignment.interruptions())
        {
            const auto start = LocalDateTimeSeconds(interruption.start_time());
            const auto end = LocalDateTimeSeconds(interruption.end_time());
            if (start < 0 || end < 0)
                return InvalidArgument("Interruption times must use YYYY-MM-DDTHH:mm.");
            if (end <= start)
                return InvalidArgument("Interruption end time must be after start time.");
            if (start < assignment_start || end > assignment_end)
                return InvalidArgument("Interruption times must fall within the assignment schedule.");
            if (IsBlank(interruption.reason()))
                return InvalidArgument("An interruption reason is required.");
        }

        for (const auto& load : assignment.passenger_loads())
        {
            const auto start = LocalDateTimeSeconds(load.start_time());
            const auto end = LocalDateTimeSeconds(load.end_time());
            if (start < 0 || end < 0)
                return InvalidArgument("Passenger-load times must use YYYY-MM-DDTHH:mm.");
            if (end <= start)
                return InvalidArgument("Passenger-load end time must be after start time.");
            if (start < assignment_start || end > assignment_end)
                return InvalidArgument("Passenger-load times must fall within the assignment schedule.");
            if (load.passengers() < 0)
                return InvalidArgument("Passenger load cannot be negative.");
        }

        for (const auto& [id, existing] : assignments_)
        {
            if (id == excluded_id)
                continue;

            std::time_t existing_start = -1;
            std::time_t existing_end = -1;
            if (!existing.start_time().empty() || !existing.end_time().empty())
            {
                existing_start = LocalDateTimeSeconds(existing.start_time());
                existing_end = LocalDateTimeSeconds(existing.end_time());
            }
            else
            {
                std::tm existing_date{};
                if (ParseIsoDate(existing.service_date(), existing_date))
                {
                    existing_start = std::mktime(&existing_date);
                    std::tm next_day = existing_date;
                    next_day.tm_mday += 1;
                    existing_end = std::mktime(&next_day);
                }
            }

            if (existing_start < 0 || existing_end < 0 ||
                assignment_end <= existing_start ||
                existing_end <= assignment_start)
                continue;

            if (existing.driver_id() == assignment.driver_id())
                return AlreadyExists("This driver overlaps another assignment.");
            if (existing.vehicle_id() == assignment.vehicle_id())
                return AlreadyExists("This vehicle overlaps another assignment.");
        }
        return grpc::Status::OK;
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
    std::map<std::string, planning::v1::PlanningAssignment> assignments_;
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
