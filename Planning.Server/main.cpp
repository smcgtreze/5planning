#include <algorithm>
#include <cctype>
#include <functional>
#include <iostream>
#include <iomanip>
#include <map>
#include <mutex>
#include <optional>
#include <ranges>
#include <sstream>
#include <string>
#include <ctime>
#include <unordered_map>

#include <grpcpp/grpcpp.h>

#include "id.h"
#include "planning.grpc.pb.h"
#include "schedule_validation.h"

namespace {

bool IsBlank(const std::string& value)
{
    return std::all_of(value.begin(), value.end(), [](unsigned char character) {
        return std::isspace(character) != 0;
    });
}

const std::string ToNormalizedCode(const std::string& value)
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
    using stopId = Id<planning::v1::Stop>;
    using driverId = Id<planning::v1::Driver>;
    using vehicleId = Id<planning::v1::Vehicle>;
    using assignmentId = Id<planning::v1::PlanningAssignment>;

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
        for (const auto& stop : stops_ | std::views::values) {
            *response->add_stops() = stop;
        }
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
        
        const auto id = NextId<planning::v1::Stop>();
        response->set_id(id.value());
        stops_.emplace(id, *response);
        return grpc::Status::OK;
    }

    grpc::Status UpdateStop(
        grpc::ServerContext*,
        const planning::v1::Stop* request,
        planning::v1::Stop* response) override
    {
        if (request->id() <= 0 || IsBlank(request->code()) || IsBlank(request->name()))
            return InvalidArgument("Stop ID, code, and name are required.");

        std::lock_guard<std::mutex> lock(mutex_);
        const stopId id(request->id());
        auto current = stops_.find(id);
        if (current == stops_.end())
            return NotFound("Stop was not found.");
        if (HasDuplicateCode(stops_, request->code(), id))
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
        if (stops_.erase(stopId(request->id())) == 0)
            return NotFound("Stop was not found.");
        return grpc::Status::OK;
    }

    grpc::Status ListDrivers(
        grpc::ServerContext*,
        const google::protobuf::Empty*,
        planning::v1::ListDriversResponse* response) override
    {
        std::lock_guard<std::mutex> lock(mutex_);
        for (const auto& driver : drivers_ | std::views::values) {
            *response->add_drivers() = driver;
        }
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
        
        const auto id = NextId<planning::v1::Driver>();
        response->set_id(id.value());
        drivers_.emplace(id, *response);
        return grpc::Status::OK;
    }

    grpc::Status UpdateDriver(
        grpc::ServerContext*,
        const planning::v1::Driver* request,
        planning::v1::Driver* response) override
    {
        if (request->id() <= 0 || IsBlank(request->code()) || IsBlank(request->name()))
            return InvalidArgument("Driver ID, code, and name are required.");
        if (auto validation = ValidateUnavailability(*request); !validation.ok())
            return validation;

        std::lock_guard<std::mutex> lock(mutex_);
        const driverId id(request->id());
        
        auto current = drivers_.find(id);
        if (current == drivers_.end())
            return NotFound("Driver was not found.");
        if (HasDuplicateCode(drivers_, request->code(), id))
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
        if (drivers_.erase(driverId(request->id())) == 0)
            return NotFound("Driver was not found.");

        std::erase_if(assignments_, [&](const auto& assignment) {
            return assignment.second.driver_id() == request->id();
        });
        
        return grpc::Status::OK;
    }

    grpc::Status ListVehicles(
        grpc::ServerContext*,
        const google::protobuf::Empty*,
        planning::v1::ListVehiclesResponse* response) override
    {
        std::lock_guard<std::mutex> lock(mutex_);
        for (const auto& vehicle : vehicles_ | std::views::values) {
            *response->add_vehicles() = vehicle;
        }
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
        
        const auto id = NextId<planning::v1::Vehicle>();
        response->set_id(id.value());
        vehicles_.emplace(id, *response);
        return grpc::Status::OK;
    }

    grpc::Status UpdateVehicle(
        grpc::ServerContext*,
        const planning::v1::Vehicle* request,
        planning::v1::Vehicle* response) override
    {
        if (request->id() <= 0 || IsBlank(request->code()) || IsBlank(request->description()))
            return InvalidArgument("Vehicle ID, code, and description are required.");

        std::lock_guard<std::mutex> lock(mutex_);
        const vehicleId id(request->id());
        auto current = vehicles_.find(id);
        if (current == vehicles_.end())
            return NotFound("Vehicle was not found.");
        if (HasDuplicateCode(vehicles_, request->code(), id))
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
        if (vehicles_.erase(vehicleId(request->id())) == 0)
            return NotFound("Vehicle was not found.");
        
        std::erase_if(assignments_, [&](const auto& assignment) {
            return assignment.second.vehicle_id() == request->id();
        });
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
        const auto week_start_seconds = std::mktime(&week_start);
        std::unordered_map<
            std::int32_t,
            std::vector<std::reference_wrapper<const planning::v1::PlanningAssignment>>>
            assignments_by_driver;
        assignments_by_driver.reserve(drivers_.size());

        for (const auto& assignment : assignments_ | std::views::values)
        {
            std::tm assignment_date{};
            if (!ParseIsoDate(assignment.service_date(), assignment_date))
                continue;
            const auto week_seconds = std::difftime(
                std::mktime(&assignment_date),
                week_start_seconds);
            if (week_seconds < 0 || week_seconds >= 7 * 24 * 60 * 60)
                continue;
            assignments_by_driver[assignment.driver_id()].push_back(std::cref(assignment));
        }

        for (const auto& driver : drivers_ | std::views::values)
        {
            auto* weekly_driver = response->add_drivers();
            *weekly_driver->mutable_driver() = driver;
            const auto matching_assignments = assignments_by_driver.find(driver.id());
            if (matching_assignments == assignments_by_driver.end())
                continue;
            for (const auto& assignment : matching_assignments->second)
                *weekly_driver->add_assignments() = assignment.get();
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
        const auto day = GetDayWindow(service_date);
        for (const auto& assignment : assignments_ | std::views::values)
            if (IsScheduledForDay(assignment, request->service_date(), day))
                AddFleetAssignment(assignment, day, *response);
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
        const auto id = NextId<planning::v1::PlanningAssignment>();
        response->set_id(id.value());
        assignments_.emplace(id, *response);
        return grpc::Status::OK;
    }

    grpc::Status UpdateAssignment(
        grpc::ServerContext*,
        const planning::v1::PlanningAssignment* request,
        planning::v1::PlanningAssignment* response) override
    {
        if (request->id() <= 0)
            return InvalidArgument("Assignment ID is required.");

        std::lock_guard<std::mutex> lock(mutex_);
        const assignmentId id(request->id());
        auto current = assignments_.find(id);
        if (current == assignments_.end())
            return NotFound("Assignment was not found.");

        const auto validation = ValidateAssignment(*request, id);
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
        if (assignments_.erase(assignmentId(request->id())) == 0)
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

    struct TimeWindow
    {
        std::time_t start;
        std::time_t end;
    };

    static TimeWindow GetDayWindow(std::tm date)
    {
        const auto start = std::mktime(&date);
        ++date.tm_mday;
        return {start, std::mktime(&date)};
    }

    static bool IsScheduledForDay(
        const planning::v1::PlanningAssignment& assignment,
        const std::string& service_date,
        const TimeWindow& day)
    {
        if (assignment.start_time().empty() && assignment.end_time().empty())
            return assignment.service_date() == service_date;

        const auto start = LocalDateTimeSeconds(assignment.start_time());
        const auto end = LocalDateTimeSeconds(assignment.end_time());
        return start >= 0 && end > start && end > day.start && start < day.end;
    }

    void AddFleetAssignment(
        const planning::v1::PlanningAssignment& assignment,
        const TimeWindow& day,
        planning::v1::DailyFleetPlan& response) const
    {
        auto* fleet_assignment = response.add_assignments();
        *fleet_assignment->mutable_assignment() = assignment;

        const auto driver = drivers_.find(driverId(assignment.driver_id()));
        if (driver != drivers_.end())
            *fleet_assignment->mutable_driver() = driver->second;

        const auto vehicle = vehicles_.find(vehicleId(assignment.vehicle_id()));
        if (vehicle == vehicles_.end())
            return;

        *fleet_assignment->mutable_vehicle() = vehicle->second;
        AddCapacityConflicts(assignment, vehicle->second, day, response);
    }

    static void AddCapacityConflicts(
        const planning::v1::PlanningAssignment& assignment,
        const planning::v1::Vehicle& vehicle,
        const TimeWindow& day,
        planning::v1::DailyFleetPlan& response)
    {
        const int capacity = vehicle.seated_places() + vehicle.standing_places();
        for (const auto& load : assignment.passenger_loads())
        {
            if (load.passengers() <= capacity)
                continue;

            const auto start = LocalDateTimeSeconds(load.start_time());
            const auto end = LocalDateTimeSeconds(load.end_time());
            if (start >= 0 && end >= 0 && (end <= day.start || start >= day.end))
                continue;

            auto* conflict = response.add_capacity_conflicts();
            conflict->set_assignment_id(assignment.id());
            conflict->set_description(
                "Passenger load " + std::to_string(load.passengers()) +
                " exceeds " + vehicle.code() + " capacity " +
                std::to_string(capacity) +
                (load.start_time().empty() ? "." : " at " + load.start_time() + "."));
        }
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
        assignmentId excluded_id)
    {
        if (assignment.driver_id() <= 0)
            return InvalidArgument("A driver is required.");
        if (assignment.vehicle_id() <= 0)
            return InvalidArgument("A vehicle is required.");

        std::tm service_date{};
        if (!ParseIsoDate(assignment.service_date(), service_date))
            return InvalidArgument("Service date must use YYYY-MM-DD.");

        const auto driver = drivers_.find(driverId(assignment.driver_id()));
        if (driver == drivers_.end())
            return NotFound("Driver was not found.");
        if (vehicles_.find(vehicleId(assignment.vehicle_id())) == vehicles_.end())
            return NotFound("Vehicle was not found.");

        TimeWindow schedule{};
        if (auto status = GetAssignmentWindow(assignment, service_date, schedule); !status.ok())
            return status;
        if (auto status = ValidateDriverAvailability(assignment, driver->second); !status.ok())
            return status;
        if (auto status = ValidateStops(assignment, schedule); !status.ok())
            return status;
        if (auto status = ValidateInterruptions(assignment, schedule); !status.ok())
            return status;
        if (auto status = ValidatePassengerLoads(assignment, schedule); !status.ok())
            return status;
        if (auto status = ValidateNoOverlaps(assignment, schedule, excluded_id); !status.ok())
            return status;

        return grpc::Status::OK;
    }

    grpc::Status GetAssignmentWindow(
        const planning::v1::PlanningAssignment& assignment,
        std::tm service_date,
        TimeWindow& schedule)
    {
        if (assignment.start_time().empty() && assignment.end_time().empty())
        {
            schedule = GetDayWindow(service_date);
            return grpc::Status::OK;
        }
        if (assignment.start_time().empty() || assignment.end_time().empty())
            return InvalidArgument("Schedule start and end times are both required.");
        if (IsBlank(assignment.timezone()))
            return InvalidArgument("A schedule time zone is required.");

        schedule.start = LocalDateTimeSeconds(assignment.start_time());
        schedule.end = LocalDateTimeSeconds(assignment.end_time());
        if (schedule.start < 0 || schedule.end < 0)
            return InvalidArgument("Schedule times must use YYYY-MM-DDTHH:mm.");
        if (schedule.end <= schedule.start)
            return InvalidArgument("Schedule end time must be after start time.");
        return grpc::Status::OK;
    }

    grpc::Status ValidateDriverAvailability(
        const planning::v1::PlanningAssignment& assignment,
        const planning::v1::Driver& driver)
    {
        const auto unavailable = std::ranges::find_if(
            driver.unavailability_events(),
            [&](const auto& event) {
                return assignment.service_date() >= event.start_date() &&
                    assignment.service_date() <= event.end_date();
            });
        if (unavailable == driver.unavailability_events().end())
            return grpc::Status::OK;

        return InvalidArgument(
            "Driver is unavailable for this date: " +
            (unavailable->description().empty() ? "unavailable" : unavailable->description()));
    }

    grpc::Status ValidateStops(
        const planning::v1::PlanningAssignment& assignment,
        const TimeWindow& schedule)
    {
        for (const auto& stop : assignment.stops())
        {
            if (stop.stop_id() != 0 && stops_.find(stopId(stop.stop_id())) == stops_.end())
                return NotFound("Scheduled stop was not found.");

            const auto arrival = LocalDateTimeSeconds(stop.arrival_time());
            const auto departure = LocalDateTimeSeconds(stop.departure_time());
            if (arrival < 0 || departure < 0)
                return InvalidArgument("Stop times must use YYYY-MM-DDTHH:mm.");
            if (departure < arrival)
                return InvalidArgument("Stop departure cannot be before arrival.");
            if (arrival < schedule.start || departure > schedule.end)
                return InvalidArgument("Stop times must fall within the assignment schedule.");
        }
        return grpc::Status::OK;
    }

    grpc::Status ValidateInterruptions(
        const planning::v1::PlanningAssignment& assignment,
        const TimeWindow& schedule)
    {
        for (const auto& interruption : assignment.interruptions())
        {
            const auto start = LocalDateTimeSeconds(interruption.start_time());
            const auto end = LocalDateTimeSeconds(interruption.end_time());
            if (start < 0 || end < 0)
                return InvalidArgument("Interruption times must use YYYY-MM-DDTHH:mm.");
            if (end <= start)
                return InvalidArgument("Interruption end time must be after start time.");
            if (start < schedule.start || end > schedule.end)
                return InvalidArgument("Interruption times must fall within the assignment schedule.");
            if (IsBlank(interruption.reason()))
                return InvalidArgument("An interruption reason is required.");
        }
        return grpc::Status::OK;
    }

    grpc::Status ValidatePassengerLoads(
        const planning::v1::PlanningAssignment& assignment,
        const TimeWindow& schedule)
    {
        for (const auto& load : assignment.passenger_loads())
        {
            const auto start = LocalDateTimeSeconds(load.start_time());
            const auto end = LocalDateTimeSeconds(load.end_time());
            if (start < 0 || end < 0)
                return InvalidArgument("Passenger-load times must use YYYY-MM-DDTHH:mm.");
            if (end <= start)
                return InvalidArgument("Passenger-load end time must be after start time.");
            if (start < schedule.start || end > schedule.end)
                return InvalidArgument("Passenger-load times must fall within the assignment schedule.");
            if (load.passengers() < 0)
                return InvalidArgument("Passenger load cannot be negative.");
        }
        return grpc::Status::OK;
    }

    static std::optional<TimeWindow> ExistingAssignmentWindow(
        const planning::v1::PlanningAssignment& assignment)
    {
        if (!assignment.start_time().empty() || !assignment.end_time().empty())
        {
            const auto start = LocalDateTimeSeconds(assignment.start_time());
            const auto end = LocalDateTimeSeconds(assignment.end_time());
            if (start < 0 || end < 0)
                return std::nullopt;
            return TimeWindow{start, end};
        }

        std::tm service_date{};
        if (!ParseIsoDate(assignment.service_date(), service_date))
            return std::nullopt;
        return GetDayWindow(service_date);
    }

    grpc::Status ValidateNoOverlaps(
        const planning::v1::PlanningAssignment& assignment,
        const TimeWindow& schedule,
        assignmentId excluded_id) const
    {
        const auto conflict = std::ranges::find_if(
            assignments_,
            [&](const auto& entry) {
                const auto& [id, existing] = entry;
                if (id == excluded_id)
                    return false;

                const auto existing_schedule = ExistingAssignmentWindow(existing);
                return existing_schedule &&
                    schedule.end > existing_schedule->start &&
                    existing_schedule->end > schedule.start &&
                    (existing.driver_id() == assignment.driver_id() ||
                        existing.vehicle_id() == assignment.vehicle_id());
            });
        if (conflict == assignments_.end())
            return grpc::Status::OK;
        if (conflict->second.driver_id() == assignment.driver_id())
            return AlreadyExists("This driver overlaps another assignment.");
        return AlreadyExists("This vehicle overlaps another assignment.");
    }

    template <typename Entity>
    Id<Entity> NextId()
    {
        return Id<Entity>(++next_id_);
    }

    template <typename EntityMap>
    static bool HasDuplicateCode(
        const EntityMap& entities,
        const std::string& code,
        const typename EntityMap::key_type& excluded_id = {})
    {
        return std::ranges::any_of(entities, [&](const auto& entry) {
            return entry.first != excluded_id &&
                ToNormalizedCode(entry.second.code()) == ToNormalizedCode(code);
        });
    }

    std::mutex mutex_;
    std::int32_t next_id_ = 0;
    std::map<stopId, planning::v1::Stop> stops_;
    std::map<driverId, planning::v1::Driver> drivers_;
    std::map<vehicleId, planning::v1::Vehicle> vehicles_;
    std::map<assignmentId, planning::v1::PlanningAssignment> assignments_;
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
