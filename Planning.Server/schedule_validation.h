#pragma once

#include <cctype>
#include <cstdlib>
#include <ctime>
#include <string>

namespace planning_validation {

inline bool ParseIsoDate(const std::string& value, std::tm& result)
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

inline bool ParseLocalDateTime(const std::string& value, std::tm& result)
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
    return result.tm_hour <= 23 && result.tm_min <= 59;
}

inline bool IntervalsOverlap(std::time_t first_start, std::time_t first_end,
    std::time_t second_start, std::time_t second_end)
{
    return first_start < second_end && second_start < first_end;
}

} // namespace planning_validation
