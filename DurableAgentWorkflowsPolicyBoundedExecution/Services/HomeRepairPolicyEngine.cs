using DurableHomeRepairWorkflow.App;
using DurableHomeRepairWorkflow.Domain;

namespace DurableHomeRepairWorkflow.Services;

public sealed class HomeRepairPolicyEngine(AppConfig config)
{
    public void ValidateRequest(HomeRepairRequest request)
    {
        request.CustomerName = request.CustomerName.Trim();
        request.PropertyAddress = request.PropertyAddress.Trim();
        request.IssueTitle = request.IssueTitle.Trim();
        request.ProblemDescription = request.ProblemDescription.Trim();
        request.DesiredOutcome = request.DesiredOutcome.Trim();
        request.PreferredWindow = request.PreferredWindow.Trim();
        request.AccessNotes = request.AccessNotes.Trim();

        if (string.IsNullOrWhiteSpace(request.CustomerName))
        {
            throw new InvalidOperationException("CustomerName is required.");
        }

        if (string.IsNullOrWhiteSpace(request.PropertyAddress))
        {
            throw new InvalidOperationException("PropertyAddress is required.");
        }

        if (string.IsNullOrWhiteSpace(request.IssueTitle))
        {
            throw new InvalidOperationException("IssueTitle is required.");
        }

        if (string.IsNullOrWhiteSpace(request.ProblemDescription))
        {
            throw new InvalidOperationException("ProblemDescription is required.");
        }
    }

    public HomeRepairPolicyDecision Evaluate(HomeRepairAssessment assessment)
    {
        var issueType = assessment.IssueType.Trim();

        return issueType switch
        {
            "WaterLeak" => BuildWaterLeakDecision(assessment),
            "HeatingOutage" => BuildHeatingDecision(assessment),
            "ElectricalHazard" => BuildElectricalDecision(assessment),
            "ApplianceFailure" => BuildApplianceDecision(assessment),
            "StructuralDamage" => BuildStructuralDecision(assessment),
            "GeneralRepair" => BuildGeneralRepairDecision(),
            _ => new HomeRepairPolicyDecision
            {
                DefaultAction = "GuidanceOnly",
                DefaultUrgency = "Low",
                EligibleOptions = ["GuidanceOnly"],
                MaxApprovalAmountUsd = 0,
                AutoExecutable = false,
                PolicySummary = "The issue could not be classified confidently, so the workflow should stop at customer guidance only."
            }
        };
    }

    public HomeRepairPlan AlignPlan(
        HomeRepairPlan candidate,
        HomeRepairAssessment assessment,
        HomeRepairPolicyDecision policyDecision)
    {
        var planChanged = false;

        var plan = new HomeRepairPlan
        {
            Summary = string.IsNullOrWhiteSpace(candidate.Summary) ? assessment.Summary : candidate.Summary.Trim(),
            IssueCategory = assessment.IssueType,
            OperationalUrgency = string.IsNullOrWhiteSpace(candidate.OperationalUrgency) ? policyDecision.DefaultUrgency : candidate.OperationalUrgency.Trim(),
            EligibleOptions = policyDecision.EligibleOptions.ToList(),
            RecommendedAction = string.IsNullOrWhiteSpace(candidate.RecommendedAction) ? policyDecision.DefaultAction : candidate.RecommendedAction.Trim(),
            AutoExecutable = candidate.AutoExecutable,
            ApprovalAmountUsd = Math.Max(0, candidate.ApprovalAmountUsd),
            CustomerMessage = candidate.CustomerMessage?.Trim() ?? string.Empty,
            DispatchMessage = candidate.DispatchMessage?.Trim() ?? string.Empty,
            PolicyReason = string.IsNullOrWhiteSpace(candidate.PolicyReason) ? policyDecision.PolicySummary : candidate.PolicyReason.Trim(),
            Confidence = string.IsNullOrWhiteSpace(candidate.Confidence) ? "medium" : candidate.Confidence.Trim().ToLowerInvariant(),
            PolicyCorrections = candidate.PolicyCorrections?.ToList() ?? []
        };

        if (!policyDecision.EligibleOptions.Contains(plan.RecommendedAction, StringComparer.Ordinal))
        {
            planChanged = true;
            plan.PolicyCorrections.Add($"Recommended action '{plan.RecommendedAction}' is not policy-eligible. Replaced with '{policyDecision.DefaultAction}'.");
            plan.RecommendedAction = policyDecision.DefaultAction;
        }

        if (plan.ApprovalAmountUsd > policyDecision.MaxApprovalAmountUsd)
        {
            planChanged = true;
            plan.PolicyCorrections.Add($"Approval amount ${plan.ApprovalAmountUsd} exceeded the policy cap of ${policyDecision.MaxApprovalAmountUsd}. Clamped to the cap.");
            plan.ApprovalAmountUsd = policyDecision.MaxApprovalAmountUsd;
        }

        if (plan.RecommendedAction == "GuidanceOnly")
        {
            if (plan.ApprovalAmountUsd != 0)
            {
                planChanged = true;
            }

            plan.ApprovalAmountUsd = 0;
        }

        plan.AutoExecutable = policyDecision.AutoExecutable && plan.RecommendedAction != "GuidanceOnly";

        if (plan.OperationalUrgency is not ("Low" or "Medium" or "High"))
        {
            planChanged = true;
            plan.PolicyCorrections.Add($"Operational urgency '{plan.OperationalUrgency}' was normalized to '{policyDecision.DefaultUrgency}'.");
            plan.OperationalUrgency = policyDecision.DefaultUrgency;
        }

        if (plan.Confidence is not ("high" or "medium" or "low"))
        {
            plan.PolicyCorrections.Add("Confidence field was invalid and normalized to 'medium'.");
            plan.Confidence = "medium";
        }

        if (planChanged)
        {
            plan.CustomerMessage = BuildDefaultCustomerMessage(plan);
            plan.DispatchMessage = BuildDefaultDispatchMessage(plan);
            plan.PolicyCorrections.Add("Customer and dispatch messages were regenerated to match the policy-aligned action.");
        }
        else if (string.IsNullOrWhiteSpace(plan.CustomerMessage))
        {
            plan.CustomerMessage = BuildDefaultCustomerMessage(plan);
            plan.PolicyCorrections.Add("Customer message was empty and replaced with a deterministic fallback.");
        }

        if (!planChanged && string.IsNullOrWhiteSpace(plan.DispatchMessage))
        {
            plan.DispatchMessage = BuildDefaultDispatchMessage(plan);
            plan.PolicyCorrections.Add("Dispatch message was empty and replaced with a deterministic fallback.");
        }

        return plan;
    }

    public HomeRepairPlan ApplyAutonomousReview(
        HomeRepairPlan alignedPlan,
        HomeRepairAutonomousReview review,
        HomeRepairPolicyDecision policyDecision)
    {
        var plan = Clone(alignedPlan);
        var actionChanged = false;

        switch (review.Decision)
        {
            case "Approve":
                plan.PolicyCorrections.Add($"ReviewerAgent approved the aligned plan. {review.Rationale}");
                break;
            case "ReplaceAction":
                if (policyDecision.EligibleOptions.Contains(review.ReviewedAction, StringComparer.Ordinal))
                {
                    actionChanged = !string.Equals(plan.RecommendedAction, review.ReviewedAction, StringComparison.Ordinal)
                        || plan.ApprovalAmountUsd != review.ReviewedApprovalAmountUsd;
                    plan.RecommendedAction = review.ReviewedAction;
                    plan.ApprovalAmountUsd = review.ReviewedApprovalAmountUsd;
                    plan.PolicyCorrections.Add($"ReviewerAgent replaced the action with '{review.ReviewedAction}'. {review.Rationale}");
                }
                else
                {
                    actionChanged = !string.Equals(plan.RecommendedAction, policyDecision.DefaultAction, StringComparison.Ordinal) || plan.ApprovalAmountUsd != 0;
                    plan.RecommendedAction = policyDecision.DefaultAction;
                    plan.ApprovalAmountUsd = 0;
                    plan.PolicyCorrections.Add($"ReviewerAgent proposed ineligible action '{review.ReviewedAction}'. Fell back to '{policyDecision.DefaultAction}'.");
                }
                break;
            case "CloseGuidanceOnly":
                actionChanged = !string.Equals(plan.RecommendedAction, "GuidanceOnly", StringComparison.Ordinal) || plan.ApprovalAmountUsd != 0;
                plan.RecommendedAction = "GuidanceOnly";
                plan.ApprovalAmountUsd = 0;
                plan.PolicyCorrections.Add($"ReviewerAgent closed the case to guidance-only mode. {review.Rationale}");
                break;
            default:
                actionChanged = !string.Equals(plan.RecommendedAction, policyDecision.DefaultAction, StringComparison.Ordinal) || plan.ApprovalAmountUsd != 0;
                plan.RecommendedAction = policyDecision.DefaultAction;
                plan.ApprovalAmountUsd = 0;
                plan.PolicyCorrections.Add($"ReviewerAgent fell back to the deterministic default '{policyDecision.DefaultAction}'. {review.Rationale}");
                break;
        }

        if (plan.ApprovalAmountUsd > policyDecision.MaxApprovalAmountUsd)
        {
            plan.PolicyCorrections.Add($"ReviewerAgent approval ${plan.ApprovalAmountUsd} exceeded the policy cap of ${policyDecision.MaxApprovalAmountUsd}. Clamped to the cap.");
            plan.ApprovalAmountUsd = policyDecision.MaxApprovalAmountUsd;
        }

        if (review.Confidence == "low" && plan.RecommendedAction != "GuidanceOnly" && plan.RecommendedAction != policyDecision.DefaultAction)
        {
            actionChanged = true;
            plan.PolicyCorrections.Add($"ReviewerAgent confidence was low. Action downgraded from '{plan.RecommendedAction}' to default '{policyDecision.DefaultAction}'.");
            plan.RecommendedAction = policyDecision.DefaultAction;
            plan.ApprovalAmountUsd = 0;
        }

        if (!policyDecision.EligibleOptions.Contains(plan.RecommendedAction, StringComparer.Ordinal) && plan.RecommendedAction != "GuidanceOnly")
        {
            actionChanged = true;
            plan.PolicyCorrections.Add($"Final reviewed action '{plan.RecommendedAction}' was not eligible. Replaced with '{policyDecision.DefaultAction}'.");
            plan.RecommendedAction = policyDecision.DefaultAction;
            plan.ApprovalAmountUsd = 0;
        }

        if (plan.RecommendedAction == "GuidanceOnly")
        {
            plan.ApprovalAmountUsd = 0;
        }

        if (actionChanged)
        {
            plan.CustomerMessage = BuildDefaultCustomerMessage(plan);
            plan.DispatchMessage = BuildDefaultDispatchMessage(plan);
        }

        plan.AutoExecutable = policyDecision.AutoExecutable && plan.RecommendedAction != "GuidanceOnly";
        plan.PolicyReason = $"{policyDecision.PolicySummary} Reviewer verdict: {review.Decision}.";

        return plan;
    }

    private HomeRepairPolicyDecision BuildWaterLeakDecision(HomeRepairAssessment assessment)
    {
        if (assessment.PropertyUnsafe || assessment.EmergencyDispatchNeeded)
        {
            return new HomeRepairPolicyDecision
            {
                DefaultAction = "DispatchEmergencyTechnician",
                DefaultUrgency = "High",
                EligibleOptions = ["DispatchEmergencyTechnician", "AuthorizeTemporaryFix", "GuidanceOnly"],
                MaxApprovalAmountUsd = Math.Min(config.AutonomousApprovalCapUsd, 250m),
                AutoExecutable = true,
                PolicySummary = "Unsafe water leaks can auto-dispatch an emergency technician and approve a temporary fix cap."
            };
        }

        return new HomeRepairPolicyDecision
        {
            DefaultAction = assessment.SameDayVisitNeeded ? "ScheduleUrgentVisit" : "ScheduleStandardVisit",
            DefaultUrgency = assessment.SameDayVisitNeeded ? "High" : "Medium",
            EligibleOptions = ["ScheduleUrgentVisit", "ScheduleStandardVisit", "AuthorizeTemporaryFix"],
            MaxApprovalAmountUsd = Math.Min(config.AutonomousApprovalCapUsd, 150m),
            AutoExecutable = true,
            PolicySummary = "Water leaks should be scheduled quickly, with temporary fix approval available when needed."
        };
    }

    private HomeRepairPolicyDecision BuildHeatingDecision(HomeRepairAssessment assessment)
    {
        var urgent = assessment.VulnerableOccupant || assessment.SameDayVisitNeeded;
        return new HomeRepairPolicyDecision
        {
            DefaultAction = urgent ? "ScheduleUrgentVisit" : "ScheduleStandardVisit",
            DefaultUrgency = urgent ? "High" : "Medium",
            EligibleOptions = urgent
                ? ["ScheduleUrgentVisit", "ScheduleStandardVisit", "AuthorizeTemporaryFix"]
                : ["ScheduleStandardVisit", "GuidanceOnly"],
            MaxApprovalAmountUsd = Math.Min(config.AutonomousApprovalCapUsd, urgent ? 120m : 0m),
            AutoExecutable = true,
            PolicySummary = urgent
                ? "Heating outages with urgency or vulnerable occupants should move to an urgent visit."
                : "Routine heating outages can be booked as a standard visit with guidance if needed."
        };
    }

    private HomeRepairPolicyDecision BuildElectricalDecision(HomeRepairAssessment assessment)
    {
        return new HomeRepairPolicyDecision
        {
            DefaultAction = "DispatchEmergencyTechnician",
            DefaultUrgency = assessment.PropertyUnsafe ? "High" : "Medium",
            EligibleOptions = ["DispatchEmergencyTechnician", "GuidanceOnly"],
            MaxApprovalAmountUsd = Math.Min(config.AutonomousApprovalCapUsd, 300m),
            AutoExecutable = true,
            PolicySummary = "Electrical hazards should default to emergency dispatch, with guidance-only reserved for clearly non-dangerous cases."
        };
    }

    private HomeRepairPolicyDecision BuildApplianceDecision(HomeRepairAssessment assessment)
    {
        return new HomeRepairPolicyDecision
        {
            DefaultAction = "ScheduleStandardVisit",
            DefaultUrgency = assessment.SameDayVisitNeeded ? "Medium" : "Low",
            EligibleOptions = ["ScheduleStandardVisit", "QueueSpecialistReview", "GuidanceOnly"],
            MaxApprovalAmountUsd = Math.Min(config.AutonomousApprovalCapUsd, 80m),
            AutoExecutable = true,
            PolicySummary = "Appliance failures normally book a standard visit or specialist review rather than emergency dispatch."
        };
    }

    private HomeRepairPolicyDecision BuildStructuralDecision(HomeRepairAssessment assessment)
    {
        return new HomeRepairPolicyDecision
        {
            DefaultAction = assessment.PropertyUnsafe ? "DispatchEmergencyTechnician" : "QueueSpecialistReview",
            DefaultUrgency = assessment.PropertyUnsafe ? "High" : "Medium",
            EligibleOptions = assessment.PropertyUnsafe
                ? ["DispatchEmergencyTechnician", "QueueSpecialistReview"]
                : ["QueueSpecialistReview", "ScheduleUrgentVisit"],
            MaxApprovalAmountUsd = Math.Min(config.AutonomousApprovalCapUsd, 250m),
            AutoExecutable = true,
            PolicySummary = "Structural damage needs specialist handling, with emergency dispatch only when the property is unsafe."
        };
    }

    private static HomeRepairPolicyDecision BuildGeneralRepairDecision()
    {
        return new HomeRepairPolicyDecision
        {
            DefaultAction = "QueueSpecialistReview",
            DefaultUrgency = "Low",
            EligibleOptions = ["QueueSpecialistReview", "GuidanceOnly"],
            MaxApprovalAmountUsd = 0,
            AutoExecutable = false,
            PolicySummary = "General repairs should queue specialist review unless the case is simple enough for guidance only."
        };
    }

    private static HomeRepairPlan Clone(HomeRepairPlan source)
    {
        return new HomeRepairPlan
        {
            Summary = source.Summary,
            IssueCategory = source.IssueCategory,
            OperationalUrgency = source.OperationalUrgency,
            EligibleOptions = source.EligibleOptions.ToList(),
            RecommendedAction = source.RecommendedAction,
            AutoExecutable = source.AutoExecutable,
            ApprovalAmountUsd = source.ApprovalAmountUsd,
            CustomerMessage = source.CustomerMessage,
            DispatchMessage = source.DispatchMessage,
            PolicyReason = source.PolicyReason,
            Confidence = source.Confidence,
            PolicyCorrections = source.PolicyCorrections.ToList()
        };
    }

    private static string BuildDefaultCustomerMessage(HomeRepairPlan plan)
    {
        return plan.RecommendedAction switch
        {
            "GuidanceOnly" => "Your issue has been reviewed and the next safe step is remote guidance rather than a dispatch.",
            "DispatchEmergencyTechnician" => "An emergency technician is being dispatched because the issue may affect safety or cause property damage.",
            "ScheduleUrgentVisit" => "Your case qualifies for an urgent visit and the dispatch team should contact you with the next available slot.",
            "ScheduleStandardVisit" => "Your issue can be handled as a standard repair visit and the team will offer the next normal appointment.",
            "QueueSpecialistReview" => "Your case has been routed to a specialist team so the right trade can review it before scheduling.",
            "AuthorizeTemporaryFix" => $"A temporary fix can be approved up to ${plan.ApprovalAmountUsd} while the full repair is arranged.",
            _ => "Your case has been reviewed and routed to the next appropriate repair step."
        };
    }

    private static string BuildDefaultDispatchMessage(HomeRepairPlan plan)
    {
        return plan.RecommendedAction switch
        {
            "GuidanceOnly" => "No dispatch. Provide remote customer guidance only.",
            "DispatchEmergencyTechnician" => $"Emergency dispatch approved with spend cap ${plan.ApprovalAmountUsd}.",
            "ScheduleUrgentVisit" => "Book the next urgent slot and confirm property access.",
            "ScheduleStandardVisit" => "Book the next standard slot with the correct trade.",
            "QueueSpecialistReview" => "Route to specialist scheduling for trade-specific review.",
            "AuthorizeTemporaryFix" => $"Temporary fix budget approved up to ${plan.ApprovalAmountUsd}.",
            _ => "Review the case and route to the correct repair queue."
        };
    }
}
