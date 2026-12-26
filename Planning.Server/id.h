#include <cstdint>
#include <functional>

template<class Tag>
class Id {
public:
    using Value = std::int32_t;
    static constexpr Value invalid_value = -1;

    constexpr Id() = default;
    explicit constexpr Id(Value value) : value_(value) {}

    constexpr Value value() const noexcept { return value_; }

    friend constexpr bool operator==(Id, Id) = default;
    friend constexpr auto operator<=>(Id, Id) = default;

private:
    Value value_ = invalid_value;
};