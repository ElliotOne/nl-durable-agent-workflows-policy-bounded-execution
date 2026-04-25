# nl-durable-agent-workflows-policy-bounded-execution

An educational local C# project showing how a small agent workflow can stay durable by combining narrow agent roles, deterministic policy alignment, idempotent execution, and persisted workflow state.

This version uses a **home repair operations** scenario with a two-agent author-review flow, deterministic policy-bounded execution, live runtime logs, and restart-safe action recovery.

## Overview

This repository demonstrates a practical durable agent control flow:

1. Load runtime configuration for endpoint, model, timeout, data directory, and approval cap.
2. Accept a repair request from the console or select a sample case.
3. Ask `CoordinatorAgent` to return a structured issue assessment and proposed action plan.
4. Run deterministic policy evaluation to derive allowed actions, urgency, and spend limits.
5. Align the model output to the policy-safe internal action set.
6. Ask `ReviewerAgent` to critique the aligned plan before execution.
7. Persist workflow state, checkpoints, and agent traces as JSON.
8. Execute the final action idempotently through a file-backed action gateway.
9. Resume pending executions after restart without duplicating side effects.

The result is a real durable workflow without pretending that free-form model output is safe to execute directly.

## What This Project Demonstrates

- Microsoft Agent Framework agent creation with `ChatClientAgent`
- OpenAI-compatible local model integration through Ollama
- Sequential author-review workflow with distinct `CoordinatorAgent` and `ReviewerAgent` roles
- Structured JSON output contracts for both agent stages
- Deterministic policy alignment that converts free-form agent suggestions into bounded internal actions
- Live runtime logging for prompts, raw model responses, policy corrections, and execution steps
- Durable JSON workflow persistence with checkpoints and agent trace capture
- Idempotent action execution and restart recovery for pending workflows

## Prerequisites

- .NET 10 SDK or later
- Ollama installed and running locally
- An OpenAI-compatible local model available through Ollama
- A pulled chat model such as:

```bash
ollama pull qwen3:8b
```

The default runtime expects Ollama's OpenAI-compatible endpoint at `http://localhost:11434/v1`.

## Quick Start

From the project root:

```bash
dotnet run --project DurableAgentWorkflowsPolicyBoundedExecution
```

Console menu:

- `1` Run sample repair case
- `2` Run custom repair case
- `3` Browse workflow queue
- `4` Open workflow trace
- `5` Resume pending executions
- `0` Exit

The app prints live runtime logs, shows policy corrections as they happen, and lets you reopen persisted workflows after execution.

## Configuration

Default settings are in `DurableAgentWorkflowsPolicyBoundedExecution/appsettings.json` under `App`.

Example:

```json
{
  "App": {
    "AgentBaseUrl": "http://localhost:11434/v1",
    "AgentApiKey": "ollama",
    "AgentModelId": "qwen3:8b",
    "AgentTimeoutSeconds": 60,
    "DataDirectory": "data/home-repair-runtime",
    "DispatchProviderName": "North Home Response",
    "ActionLeadTimeMinutes": 20,
    "AutonomousApprovalCapUsd": 250.0
  }
}
```

Environment variable overrides use prefix `REPAIRWF_`:

- `REPAIRWF_App__AgentBaseUrl`
- `REPAIRWF_App__AgentApiKey`
- `REPAIRWF_App__AgentModelId`
- `REPAIRWF_App__AgentTimeoutSeconds`
- `REPAIRWF_App__DataDirectory`
- `REPAIRWF_App__DispatchProviderName`
- `REPAIRWF_App__ActionLeadTimeMinutes`
- `REPAIRWF_App__AutonomousApprovalCapUsd`

## How It Works

1. `Program.cs` loads config, builds the logger, store, policy engine, agent workflow, and action gateway, then starts the console loop.
2. `AgentFrameworkHomeRepairAgentWorkflow` builds prompts and instructions for `CoordinatorAgent` and `ReviewerAgent`, captures raw model output, and parses structured JSON contracts.
3. `CoordinatorAgent` assigns the initial issue classification and proposes a repair plan.
4. `HomeRepairPolicyEngine` computes the trusted urgency, allowed action set, approval cap, and policy-safe aligned plan.
5. `ReviewerAgent` critiques the aligned plan and can approve, replace, downgrade, or close it inside the deterministic policy envelope.
6. `HomeRepairWorkflowEngine` persists workflow state, records checkpoints, logs transitions, and decides whether the workflow should execute or close in guidance-only mode.
7. `FileBackedRecoveryActionGateway` executes the final action with idempotency protection and stores action results in a file-backed ledger.
8. `JsonWorkflowStore` persists workflows so they can be reopened and resumed after restart.

## Project Structure

```text
.
+-- DurableAgentWorkflowsPolicyBoundedExecution.slnx
+-- DurableAgentWorkflowsPolicyBoundedExecution/
|   +-- DurableAgentWorkflowsPolicyBoundedExecution.csproj
|   +-- Program.cs
|   +-- appsettings.json
|   +-- App/
|   |   +-- AppConfig.cs
|   +-- Domain/
|   |   +-- HomeRepairAssessmentModels.cs
|   |   +-- HomeRepairPlan.cs
|   |   +-- HomeRepairRequest.cs
|   |   +-- HomeRepairWorkflow.cs
|   +-- Llm/
|   |   +-- AgentFrameworkHomeRepairAgentWorkflow.cs
|   |   +-- HomeRepairAgentWorkflowContracts.cs
|   |   +-- IHomeRepairAgentWorkflow.cs
|   +-- Persistence/
|   |   +-- JsonWorkflowStore.cs
|   +-- Services/
|       +-- FileBackedRecoveryActionGateway.cs
|       +-- HomeRepairPolicyEngine.cs
|       +-- HomeRepairWorkflowEngine.cs
|       +-- IRecoveryActionGateway.cs
|       +-- IWorkflowRuntimeLogger.cs
|       +-- SampleCaseFactory.cs
+-- DurableAgentWorkflowsPolicyBoundedExecution.Tests/
|   +-- DurableAgentWorkflowsPolicyBoundedExecution.Tests.csproj
|   +-- HomeRepairWorkflowEngineTests.cs
+-- LICENSE
+-- README.md
```

## Control Guarantees

- Agent output is never executed directly
- The first agent assigns the initial issue classification, but trusted urgency and allowed actions come from deterministic policy code
- All final actions are restricted to a bounded internal action set such as `ScheduleUrgentVisit` or `DispatchEmergencyTechnician`
- Customer and dispatch messages are regenerated when policy changes the model's proposed action
- Workflow state, checkpoints, and agent traces are persisted before and after execution transitions
- The action gateway uses an idempotency key so retries and recovery do not duplicate side effects
- Pending executions can be resumed after restart if a workflow was already ready to execute

## Tests

Run the test project from the repo root:

```bash
dotnet test DurableAgentWorkflowsPolicyBoundedExecution.slnx
```

The current test suite covers:

- guidance-only closure for low-risk cases
- policy correction of invalid model actions
- reviewer downgrade to deterministic defaults
- duplicate-safe recovery of pending executions

## License

See the [LICENSE](LICENSE) file for details.

## Contributing

Contributions are welcome for improvements within current project scope.

Suggested areas:

- Preserve more request details like access notes and preferred windows in regenerated messages
- Add explicit timeout classification for local-model cancellations
- Extend the persistence model with richer workflow history or analytics
- Replace the file-backed action ledger with a transactional store for concurrent execution
- Add more scenario tests for malformed JSON, timeout handling, and reviewer overrides
