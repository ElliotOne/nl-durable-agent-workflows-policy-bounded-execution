using DurableHomeRepairWorkflow.Domain;

namespace DurableHomeRepairWorkflow.Services;

public static class SampleCaseFactory
{
    public static IReadOnlyList<HomeRepairRequest> Create()
    {
        return
        [
            new HomeRepairRequest
            {
                CustomerName = "Maya Patel",
                PropertyAddress = "18 Birch Mews, Manchester",
                IssueTitle = "Kitchen leak under the sink",
                PreferredWindow = "Today after 16:00",
                AccessNotes = "Call on arrival. Parking behind the row houses.",
                DesiredOutcome = "Stop the leak and make the kitchen safe today.",
                ProblemDescription = "Water is leaking under the sink and it is spreading across the kitchen floor. I have a toddler at home.",
                HasVulnerableOccupant = true
            },
            new HomeRepairRequest
            {
                CustomerName = "Jonas Reed",
                PropertyAddress = "41 North Street, Leeds",
                IssueTitle = "Boiler not heating the home",
                PreferredWindow = "Tomorrow morning",
                AccessNotes = "Key safe code available after booking.",
                DesiredOutcome = "Need heating restored before tonight if possible.",
                ProblemDescription = "The boiler starts but there is no heat or hot water. The home is cold and the outside temperature is dropping.",
                HasVulnerableOccupant = false
            },
            new HomeRepairRequest
            {
                CustomerName = "Ava Morris",
                PropertyAddress = "6 Rowan Court, Bristol",
                IssueTitle = "Faulty oven",
                PreferredWindow = "Any weekday after 09:00",
                AccessNotes = "Concierge can grant access.",
                DesiredOutcome = "Book a non-emergency visit this week.",
                ProblemDescription = "The oven trips the circuit after a few minutes, but there is no smoke and the rest of the kitchen is working.",
                HasVulnerableOccupant = false
            }
        ];
    }
}
