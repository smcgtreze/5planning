using Microsoft.VisualStudio.TestTools.UnitTesting;
using Planning.Client;
using Planning.Contracts;

namespace Planning.Client.Tests;

[TestClass]
public sealed class FleetScheduleEditorTests
{
    [TestMethod]
    public void SnapDelta_RoundsToNearestQuarterHourInBothDirections()
    {
        Assert.AreEqual(0, FleetScheduleEditor.SnapDelta(9));
        Assert.AreEqual(15, FleetScheduleEditor.SnapDelta(10));
        Assert.AreEqual(-15, FleetScheduleEditor.SnapDelta(-10));
        Assert.AreEqual(30, FleetScheduleEditor.SnapDelta(40));
    }

    [TestMethod]
    public void SnapTimelineMinute_MapsTimelineEdgesAndSnapsToQuarterHour()
    {
        Assert.AreEqual(0, FleetScheduleEditor.SnapTimelineMinute(0, 1920));
        Assert.AreEqual(15, FleetScheduleEditor.SnapTimelineMinute(19, 1920));
        Assert.AreEqual(720, FleetScheduleEditor.SnapTimelineMinute(960, 1920));
        Assert.AreEqual(1440, FleetScheduleEditor.SnapTimelineMinute(1920, 1920));
    }

    [TestMethod]
    public void TryResize_ChangesOnlySelectedEndpointAndPreservesRelatedTimes()
    {
        var assignment = new PlanningAssignment
        {
            StartTime = "2026-12-27T08:00",
            EndTime = "2026-12-27T10:00"
        };
        assignment.Stops.Add(new ScheduleStop
        {
            ArrivalTime = "2026-12-27T08:30",
            DepartureTime = "2026-12-27T08:40"
        });
        assignment.Interruptions.Add(new ScheduleInterruption
        {
            StartTime = "2026-12-27T09:00",
            EndTime = "2026-12-27T09:15",
            Reason = "Break"
        });
        assignment.PassengerLoads.Add(new PassengerLoad
        {
            StartTime = "2026-12-27T08:40",
            EndTime = "2026-12-27T09:30",
            Passengers = 12
        });

        Assert.IsTrue(FleetScheduleEditor.TryResize(assignment, true, -15, out var error), error);
        Assert.AreEqual("2026-12-27T07:45", assignment.StartTime);
        Assert.AreEqual("2026-12-27T10:00", assignment.EndTime);

        Assert.IsTrue(FleetScheduleEditor.TryResize(assignment, false, 30, out error), error);
        Assert.AreEqual("2026-12-27T07:45", assignment.StartTime);
        Assert.AreEqual("2026-12-27T10:30", assignment.EndTime);
        Assert.AreEqual("2026-12-27T08:30", assignment.Stops[0].ArrivalTime);
        Assert.AreEqual("2026-12-27T08:40", assignment.Stops[0].DepartureTime);
        Assert.AreEqual("2026-12-27T09:00", assignment.Interruptions[0].StartTime);
        Assert.AreEqual("2026-12-27T09:15", assignment.Interruptions[0].EndTime);
        Assert.AreEqual("2026-12-27T08:40", assignment.PassengerLoads[0].StartTime);
        Assert.AreEqual("2026-12-27T09:30", assignment.PassengerLoads[0].EndTime);
    }

    [TestMethod]
    public void TryResize_RejectsNonPositiveDurationWithoutChangingAssignment()
    {
        var assignment = new PlanningAssignment
        {
            StartTime = "2026-12-27T08:00",
            EndTime = "2026-12-27T09:00"
        };

        Assert.IsFalse(FleetScheduleEditor.TryResize(assignment, true, 60, out var error));
        Assert.AreEqual("2026-12-27T08:00", assignment.StartTime);
        Assert.AreEqual("2026-12-27T09:00", assignment.EndTime);
        Assert.IsTrue(error.Contains("positive duration", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void TryResize_ChangesVisibleStartAndPreservesEndAcrossMidnight()
    {
        var assignment = new PlanningAssignment
        {
            StartTime = "2026-12-27T22:30",
            EndTime = "2026-12-28T00:15"
        };

        Assert.IsTrue(FleetScheduleEditor.TryResize(assignment, true, -15, out var error), error);

        Assert.AreEqual("2026-12-27T22:15", assignment.StartTime);
        Assert.AreEqual("2026-12-28T00:15", assignment.EndTime);
    }

    [TestMethod]
    public void TryShiftTimes_ShiftsAllScheduleIntervalsAcrossMidnight()
    {
        var assignment = new PlanningAssignment
        {
            Id = 42,
            DriverId = 7,
            VehicleId = 9,
            ServiceDate = "2026-12-27",
            Timezone = "Europe/Lisbon",
            StartTime = "2026-12-27T23:45",
            EndTime = "2026-12-28T01:00"
        };
        assignment.Stops.Add(new ScheduleStop
        {
            Id = 3,
            StopId = 11,
            ArrivalTime = "2026-12-27T23:50",
            DepartureTime = "2026-12-28T00:00"
        });
        assignment.Interruptions.Add(new ScheduleInterruption
        {
            Id = 5,
            StartTime = "2026-12-27T23:55",
            EndTime = "2026-12-28T00:10",
            Reason = "Break"
        });
        assignment.PassengerLoads.Add(new PassengerLoad
        {
            Id = 6,
            StartTime = "2026-12-28T00:10",
            EndTime = "2026-12-28T00:45",
            Passengers = 12
        });

        var shifted = assignment.Clone();
        Assert.IsTrue(FleetScheduleEditor.TryShiftTimes(shifted, 30, out var error), error);

        Assert.AreEqual("2026-12-28T00:15", shifted.StartTime);
        Assert.AreEqual("2026-12-28T01:30", shifted.EndTime);
        Assert.AreEqual("2026-12-28T00:20", shifted.Stops[0].ArrivalTime);
        Assert.AreEqual("2026-12-28T00:30", shifted.Stops[0].DepartureTime);
        Assert.AreEqual("2026-12-28T00:25", shifted.Interruptions[0].StartTime);
        Assert.AreEqual("2026-12-28T00:40", shifted.Interruptions[0].EndTime);
        Assert.AreEqual("2026-12-28T00:40", shifted.PassengerLoads[0].StartTime);
        Assert.AreEqual("2026-12-28T01:15", shifted.PassengerLoads[0].EndTime);
        Assert.AreEqual(assignment.Id, shifted.Id);
        Assert.AreEqual(assignment.ServiceDate, shifted.ServiceDate);
        Assert.AreEqual(assignment.Timezone, shifted.Timezone);
        Assert.AreEqual(assignment.Stops[0].Id, shifted.Stops[0].Id);
        Assert.AreEqual(assignment.Interruptions[0].Reason, shifted.Interruptions[0].Reason);
        Assert.AreEqual(assignment.PassengerLoads[0].Passengers, shifted.PassengerLoads[0].Passengers);
    }

    [TestMethod]
    public void TryShiftTimes_RejectsMalformedIntervalsWithoutChangingSourceAssignment()
    {
        var assignment = new PlanningAssignment
        {
            StartTime = "2026-12-27T08:00",
            EndTime = "2026-12-27T09:00"
        };
        assignment.Stops.Add(new ScheduleStop
        {
            ArrivalTime = "not-a-time",
            DepartureTime = "2026-12-27T08:30"
        });
        var candidate = assignment.Clone();

        Assert.IsFalse(FleetScheduleEditor.TryShiftTimes(candidate, 15, out var error));
        Assert.AreEqual("2026-12-27T08:00", assignment.StartTime);
        Assert.AreEqual("2026-12-27T09:00", assignment.EndTime);
        Assert.IsTrue(error.Contains("scheduled stop", StringComparison.OrdinalIgnoreCase));
    }
}
