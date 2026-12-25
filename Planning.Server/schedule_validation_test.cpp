#include "schedule_validation.h"

#include <cassert>
#include <ctime>
#include <string>

namespace {

std::time_t Seconds(const std::string& value)
{
    std::tm parsed{};
    if (!planning_validation::ParseLocalDateTime(value, parsed))
        return -1;
    return std::mktime(&parsed);
}

} // namespace

int main()
{
    std::tm date{};
    assert(planning_validation::ParseIsoDate("2026-12-25", date));
    assert(!planning_validation::ParseIsoDate("2026-02-30", date));

    std::tm midnight{};
    assert(planning_validation::ParseLocalDateTime("2026-12-25T23:30", midnight));
    assert(!planning_validation::ParseLocalDateTime("2026-12-25T24:00", midnight));

    const auto night_start = Seconds("2026-12-25T23:00");
    const auto night_end = Seconds("2026-12-26T01:00");
    const auto early_end = Seconds("2026-12-26T00:30");
    assert(planning_validation::IntervalsOverlap(night_start, night_end,
        Seconds("2026-12-26T00:00"), early_end));
    assert(!planning_validation::IntervalsOverlap(night_start, night_end,
        Seconds("2026-12-26T01:00"), Seconds("2026-12-26T02:00")));
    return 0;
}
