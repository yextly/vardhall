---
title: Rules of your own
summary: >
  Lets a team write its own rules that set vulnerabilities aside as "not urgent", without a rule ever being able to hide what is urgent, used by attackers or not known.
status: OPEN
related: []
supersedes: []
---

# Rules of your own

Lets a team write its own rules that set vulnerabilities aside as "not urgent", without a rule ever being able to hide what is urgent, used by attackers or not known.

This is a proposal. Nothing of it is built.

## 1. Metadata

```yaml
profile: high-risk
mode: create
owner: TBD
stakeholders: [editors, administrators, readers of the pages]
target_repositories: [vardhall]
affected_systems: [hub, web pages, database]
implementation_readiness: blocked
risk_level: high
blocking_decisions: [OQ-001, OQ-002, OQ-003, OQ-004]
related_issues: []
```

The profile is high-risk because a wrong rule could hide a vulnerability that matters.

The labels in square brackets say how something is known. `REPOSITORY-CONFIRMED` was read in the code of `main` after #77. `EXTERNALLY-VERIFIED` was read on the page that is named, on 2026-12-29.

## 2. Executive feature summary

Vardhall has one built-in rule, "low risk". A team that wants another one, such as "kernel headers in our images are not urgent", has to decide about each line by hand.

With this feature an editor fills in a form: which vulnerabilities, for which products, why, and until when. The rule first only counts, and the page shows what it would set aside. Then somebody turns it on.

**The most important property:** some limits are outside of the rules, in the code, and no rule can turn them off. The worst that a wrong rule can do is to set aside something that is neither urgent nor used by attackers. High and critical ones are only reached when somebody chose that in the rule.

**The technology:** plain C# records with a fixed list of conditions, kept as JSON in PostgreSQL. No rule engine, no expression language and no new package. Section 14 says why.

## 3. Problem statement and current state

- There is one rule, `RuleKind.LowRisk`, with fixed conditions. Its row has only a mode, a person and a time. [REPOSITORY-CONFIRMED: `src/Hub/Rules/QuietSet.cs`, `src/Hub/Storage/Rule.cs`]
- It has three modes: off, only count, on. [REPOSITORY-CONFIRMED: `CheckMode`]
- What it matches is worked out at each reading and never stored, so a line comes back by itself when a value changes. [REPOSITORY-CONFIRMED: `Snapshot.GetGroup`]
- The order is fixed: a decision, then a false alarm, then an exception, then the rule. What attackers used once after somebody decided about it stays open before all but the decision. Otherwise it only keeps the rule away. [REPOSITORY-CONFIRMED: `Snapshot.GetGroup`, `Snapshot.MatchesRule`]
- The same problem can have several numbers and several sources. One record that is not harmless keeps all the linked ones open. [REPOSITORY-CONFIRMED: `QuietSet`, `LinkedNumbers`]
- Vardhall looks for attacks every hour, but only while a decision needs it or the built-in rule is not off. [REPOSITORY-CONFIRMED: `DecisionReader.KeepAttacksAsync`]
- The answer of a source that is silent now is kept and still counts. [REPOSITORY-CONFIRMED: `HubReader`]

## 4. Actors, users, and expected value

| Who | What they get |
| --- | --- |
| Editor or administrator | Writes a rule once instead of the same decision many times |
| Reader | Sees which rule holds a line, why, and who wrote it |
| Auditor | Sees who changed which rule, from what to what |
| Whoever runs Vardhall | Nothing new to install |

## 5. Goals

- A team can say "not urgent" for a whole group of vulnerabilities, with a reason.
- Everybody can see what a rule does before it counts.
- No rule can hide what is urgent, used by attackers or not known.

## 6. Non-goals

- A rule never says "not affected". Only a person decides that.
- No rules about the end of support, uploads or environments that are old.
- No rule that raises something, sends a message or stops a delivery.
- No scripts, and no language that somebody has to learn.
- No download of rules from the internet.
- Not in the first version: files with rules to export and import, copying a rule, CVE numbers as a condition (a decision does that already), and single environments.

## 7. Scope and boundaries

The hub reads the rules from its database and applies them to what the plugins answered. Plugins do not know them. The rules need sign-in, as the built-in one does, because otherwise nobody is known by name. [REPOSITORY-CONFIRMED: `RuleApi.Map`]

## 8. Evidence and source inventory

- Code: `main` after #77, in `src/Hub/Rules`, `src/Hub/Reading/Snapshot.cs`, `src/Hub/Storage`, `src/Plugins/Protos/plugins.proto`, `Directory.Packages.props`.
- Pages that were read: the [language definition of CEL](https://github.com/google/cel-spec/blob/master/doc/langdef.md), [RulesEngine](https://github.com/microsoft/RulesEngine) and its [page about safe types](https://github.com/microsoft/RulesEngine/blob/main/docs/explanation/type-security-model.md), [how to integrate OPA](https://www.openpolicyagent.org/docs/latest/integration/), [JSON in Npgsql](https://www.npgsql.org/efcore/mapping/json.html), [unknown members in System.Text.Json](https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/missing-members), [strict JSON](https://learn.microsoft.com/dotnet/api/system.text.json.jsonserializeroptions.strict), [`FileSystemName.MatchesSimpleExpression`](https://learn.microsoft.com/dotnet/api/system.io.enumeration.filesystemname.matchessimpleexpression).
- Version, license and dependencies of each package: the registry of nuget.org.
- Tried on .NET 11: how `System.Text.Json` reads a field that is there twice, a number instead of a name, and an empty list.
- **Not tried:** none of the libraries of section 14 was run, and no speed was measured.

## 9. Assumptions, constraints, and dependencies

- **Constraint:** the hub does not reach the internet. [REPOSITORY-CONFIRMED: the hub only talks to its plugins and its database]
- **Assumption:** a team has some tens of rules, not thousands. [PROPOSED]
- **Assumption:** one hub runs at a time, as today. [USER-CONFIRMED: the owner, 2026-12-29]

## 10. Domain model and glossary

| Word | Meaning |
| --- | --- |
| **Finding** | One vulnerability in one component of one build, from one source |
| **Line** | One vulnerability in one version of a component, across all builds, as the pages show it |
| **Condition** | One question about a finding. "Not known" counts as no |
| **Rule** | Name, reason, conditions, products, last day, mode |
| **Limits** | What always holds, whatever a rule says |
| **Set aside** | Not urgent. It leaves the open ones and has its own filter |
| **Would be set aside** | The same for a rule that only counts. It is still open |
| **Product** | What the builds of one name and kind have in common (`ProductKey`), as for decisions. An application and the container that ships it are two products |

A rule matches a finding only when **every** condition says yes.

### Conditions of the first version

| Condition | Example | Good to know |
| --- | --- | --- |
| Severity at most | Medium | **Always there.** The form starts with medium. High or critical has to be chosen |
| Likelihood below (EPSS) | 1 % | Above 0 and less than 10 %. From 10 % on everything is urgent, so more would ask nothing |
| Kind of component | `deb`, `nuget` | A component without a package URL has no kind, so it does not match |
| Name of the component | `linux-*` | The name with its group. A pattern needs at least one letter or digit |

At least one of the last three is required. All of these are in the data today. [REPOSITORY-CONFIRMED: `Finding`, `Vulnerability`, `ComponentName`] "No fixed version exists" is not, see OQ-005.

### Limits that no rule can change

1. No rule sets aside what attackers use, or used once. Vardhall looks for that every hour while any rule counts or is on.
2. No rule sets aside what is urgent. [PROPOSED, OQ-001]
3. No rule sets aside what is not known: the severity, the likelihood, or whether attackers use it.
4. No rule sets aside anything in a build that a source did not look at, while a source never answered, or while it cannot be reached and its last answer is too old. Every failed contact counts as "cannot be reached", also the question whether the plugin works. [PROPOSED for the age, OQ-004]
5. A decision and a false alarm come before every rule. So does an exception, in the environments where it counts. In the others the rule counts, as today.

**What "urgent" is here.** The worst severity of all linked records and the highest likelihood of all linked records, each found on its own, and then combined with the same numbers as on the pages. One source can say "high, 0.5 %" and another "low, 5 %". Neither is urgent alone, and together they are. The pages combine only the records of one number, so the limit is stricter than the word on the pages. The pages do not change.

**What "not known" is here.** The same as for the built-in rule: every linked record has to say the severity and whether attackers use it. For the likelihood one record with the same number is enough, but not one that is about several CVE numbers. [REPOSITORY-CONFIRMED: `QuietSet`, `CoverSet.FindRated`]

### Examples

The names and values are invented. The rule "Kernel headers" asks for the kind `deb`, the name `linux-*` and at most medium.

| Finding | Result | Why |
| --- | --- | --- |
| `linux-libc-dev`, medium, 0.2 %, not used by attackers | Set aside | Every condition says yes |
| `linux-libc-dev`, medium, no likelihood | Open | Limit 3, although the rule does not ask for the likelihood |
| `linux-libc-dev`, low, used by attackers | Open | Limit 1 |
| `linux-libc-dev`, critical, 0.9 % | Open | The rule goes only up to medium |
| `linux-libc-dev`, high with 0.5 % in one source, low with 5 % in another | Open | Limit 2, together they are urgent |
| `openssl`, low, 0.1 % | Open | The name does not match |

## 11. Functional requirements

#### FR-001: Write a rule
- **Behavior:** An editor creates, changes and deletes rules in a form. A name, a reason, a highest severity and at least one more condition are required.
- **Actor/trigger:** Editor or administrator.
- **Expected outcome:** The rule is stored and listed with who changed it last.
- **Error behavior:** What is not valid is refused with a sentence next to the field, and nothing is stored. This includes a condition that asks nothing, such as the pattern `*`, and a request with an unknown field or a field that is there twice.

#### FR-002: Match a finding
- **Behavior:** A rule matches when every condition says yes. The severity and the likelihood are the worst of all linked records.
- **Actor/trigger:** Every reading of the hub.
- **Expected outcome:** Not known counts as no.

#### FR-003: Keep the limits
- **Behavior:** The limits of section 10 are checked before any rule and are the same for every rule, the built-in one included.
- **Actor/trigger:** Every reading of the hub, and the hourly look for attacks.
- **Expected outcome:** Nothing in a rule can turn a limit off.

#### FR-004: Count first
- **Behavior:** A new rule only counts. Each change except the one of the name or the reason sets it back to only count.
- **Actor/trigger:** Saving a rule.
- **Expected outcome:** Only a separate click of a person turns a rule on.
- **Provenance:** PROPOSED.

#### FR-005: Show the effect before saving
- **Behavior:** The form shows how many lines the rule matches now, how many of them are in use, examples, and how many stay open because a value is not known.
- **Actor/trigger:** Somebody edits the form.
- **Expected outcome:** It also says that new vulnerabilities will match too.
- **Error behavior:** When limit 4 holds for all builds, because a source is missing, it says so and shows no number. It never shows 0 instead. A single build that nobody looked at is only counted as "not known".

#### FR-006: Limit a rule to products
- **Behavior:** A rule counts everywhere or for chosen products. Everywhere has to be chosen on purpose.
- **Expected outcome:** A container is chosen by its full name with the registry, and separately from the applications in it. A product that does not exist any more matches nothing. A rule that says both everywhere and products, or neither, is refused.

#### FR-007: End a rule
- **Behavior:** A rule can have a last day, in UTC as for decisions. From the next day on it matches nothing, and the page says that it ended.

#### FR-008: Say why a line is set aside
- **Behavior:** The page of the vulnerability and the list name every rule that is on and holds it, with the reason of that rule.
- **Expected outcome:** No text of the built-in rule appears for another rule.

#### FR-009: Count rules one by one
- **Behavior:** The number of a rule is what it matches and what no decision, false alarm or exception holds completely. What an exception holds only in some environments is included. A line that two rules match is in both numbers, and once in the total.
- **Expected outcome:** "Set aside" and "would be set aside" are never added together. The pages show them as two things.

#### FR-010: Record every change
- **Behavior:** The audit log gets who created, changed, turned on, turned off or deleted a rule, with the whole rule before and after.
- **Expected outcome:** Nothing is shortened. A change that cannot be recorded is not made.

#### FR-011: Refuse old changes
- **Behavior:** Every change names the version of the rule that the person saw, also turning it on and deleting it. When it is not the newest, the change is refused and the new state is shown.

#### FR-012: Turn off what cannot be read
- **Behavior:** A stored rule that this version does not know completely, or would not accept in the form, matches nothing, and the pages say so.
- **Expected outcome:** What is unknown is never left out, because the rule would then match more.

## 12. Non-functional requirements

#### NFR-001: Speed
- **Requirement:** The rules must not make the pages noticeably slower.
- **Target:** UNRESOLVED. Measure one reading with 0, 10 and 100 rules on invented data in Slice 2, and set the target with the numbers.

#### NFR-002: Same result every time
- **Requirement:** The same data, rules and day always give the same result. The order of the rules does not matter.

#### NFR-003: No code from outside
- **Requirement:** Nothing in a rule is run, compiled or used as a regular expression.

#### NFR-004: Bounded input
- **Requirement:** The number of rules and the length of each text and list have a maximum.
- **Target:** PROPOSED: 200 rules, 200 characters for a name or pattern, 50 patterns, 50 kinds of component, 200 products, 2,000 characters for a reason.

#### NFR-005: Usable without a mouse
- **Requirement:** The form works with the keyboard and a screen reader, as the other forms do.

## 13. Acceptance criteria

#### AC-001: A rule that asks nothing
Traces to: FR-001
A rule without a second condition, with the pattern `*` or `?*`, or with a likelihood of 10 % or more is refused, and nothing is stored. The same is true for a request with an unknown field, or a field that is there twice.

#### AC-002: Every condition counts
Traces to: FR-002, NFR-002
A rule for `deb` and `linux-*` matches `linux-libc-dev` and not `openssl`, in any order of the rules.

#### AC-003: A missing value never matches
Traces to: FR-002, FR-003
A finding without a severity, a likelihood or a statement about attackers stays open with every kind of condition, also with a rule that asks only for the name.

#### AC-004: What attackers use stays open
Traces to: FR-003
Given the built-in rule is off, one rule is on, and nobody opens a page, when a source reports an attack and no longer reports it two hours later, then no rule sets it aside.

#### AC-005: What is urgent stays open
Traces to: FR-003
With a rule up to critical that matches the name, "high, 0.5 %" from one source and "low, 5 %" from another stay open, also under two linked numbers.

#### AC-006: A source that does not answer
Traces to: FR-003, FR-005
While a source never answered, or the last contact failed and its last answer is older than the limit, every rule sets nothing aside, and the page shows "not known" instead of a number. This is also true when the answer says that it is valid for longer. A source that works and gave such an answer does not stop the rules.

#### AC-007: High and critical have to be chosen
Traces to: FR-001, FR-002
Given a rule for `linux-*` that was made with the form as it opens, when a critical vulnerability with 0.9 % appears, then it is open.

#### AC-008: A changed rule only counts
Traces to: FR-004
Given a rule is on, when somebody changes its pattern, then it only counts, and what no other rule holds is open.

#### AC-009: The preview is right
Traces to: FR-005, FR-009
The number in the form is the same as the number on the page after the rule was saved, for the same reading.

#### AC-010: Another product
Traces to: FR-006
A rule for application A leaves the same component open in application B, in a container that both use, and in a container with the same short name from another registry.

#### AC-011: The day after
Traces to: FR-007
On its last day a rule still matches. On the next day in UTC its findings are open without anybody doing something.

#### AC-012: Two rules in different modes
Traces to: FR-008, FR-009
Given one rule is on and another only counts, both match line 1, and only the second one matches line 2. Then line 1 is set aside and names the first rule, line 2 is open, and the total of what is set aside is 1.

#### AC-013: The log
Traces to: FR-010
A change of a rule with the longest texts is in the audit log, complete before and after. Turning it on, turning it off and deleting it are there too. When the log cannot be written, the rule is not changed.

#### AC-014: Two people
Traces to: FR-011
Given A looks at a rule and B changes its pattern, when A saves it, deletes it or turns it on, then this is refused and A sees the new pattern.

#### AC-015: A rule from a newer version
Traces to: FR-012
A stored rule with an unknown condition, an unknown limit such as an environment, a number instead of a severity, an empty list, the pattern `*`, or with both or neither of everywhere and products matches nothing, and a notice names it.

#### AC-016: Limits of the input
Traces to: NFR-003, NFR-004
One more than each maximum is refused. The pattern `(a+)+` matches only a component with this name.

#### AC-017: Speed
Traces to: NFR-001
The measurement is in the pull request of Slice 2, and later slices stay within the target that was agreed.

#### AC-018: Keyboard and permissions
Traces to: FR-001, NFR-005
A rule can be created, and turned on, with the keyboard alone. A viewer sees the rules, and each request of a viewer to change one is refused.

## 14. Options considered

| Option | For | Against |
| --- | --- | --- |
| **A. Fixed conditions in C#** | Nothing to learn, no package, a form is simple, and "not known" is handled in one place | A new kind of condition needs a release |
| **B. CEL** | Made for this: it always ends, has no side effects | See below |
| **C. RulesEngine** | Rules as JSON | Its conditions are C# lambda expressions in strings |
| **D. OPA** | Strong and common for policies | Another service to run beside the hub, and another language |
| **E. NRules, or C# scripts** | Full power | Made for developers, not for a form. A script can do whatever the hub can |

**Why not CEL now.** Three reasons:

- In CEL, a field that is not set gives its **default value** instead of an error. [EXTERNALLY-VERIFIED: language definition] A likelihood that nobody gave would then be 0, and "below 1 %" would be true. This is exactly the mistake that must not happen. It can be avoided, but each rule or each binding has to get it right.
- Also, `error && false` is false. [EXTERNALLY-VERIFIED: language definition, read as a summary] So an expression can hide that a value was missing, and the page could not explain it.
- There are two packages for .NET. [Cel.NET](https://www.nuget.org/packages/Cel.NET) 2.3.1 is nearly all the work of one person and brings Avro, gRPC, Protobuf, NodaTime and Newtonsoft.Json. [Cel](https://www.nuget.org/packages/Cel) is at 0.3.3. [EXTERNALLY-VERIFIED: nuget.org and the contributors on GitHub]

**Why not RulesEngine.** The project itself says that "rule expressions are strings that come from a rules store, so they must not be able to call arbitrary code", and gives settings for it. [EXTERNALLY-VERIFIED: page about safe types] It is better to have no expressions at all.

**Why not OPA.** Outside of Go it runs as a service beside the hub, or as WebAssembly. [EXTERNALLY-VERIFIED: integration page]

## 15. Design decisions

#### DEC-001: Fixed conditions, no engine
- **Status:** proposed
- **Context:** Rules decide what people do not see.
- **Options considered:** Section 14.
- **Selected option:** A.
- **Rationale:** The list of useful conditions is short, and the limits have to see each value before a rule does.
- **Consequences:** A new kind of condition is a pull request. "Or" is written as two rules.
- **Evidence:** Section 14.
- **Revisit trigger:** Teams ask for conditions that the form cannot say. CEL can then become one more kind of condition behind the same limits.

#### DEC-002: The limits are code, not rules
- **Status:** proposed
- **Context:** A rule can be wrong.
- **Options considered:** A built-in rule with the highest priority, or a check before all rules.
- **Selected option:** One check before all rules, used by the built-in rule too.
- **Rationale:** There is no priority to get wrong, and one place to test.
- **Consequences:** "Low risk" keeps its own stricter conditions. Everything that it matches is below "urgent", so nothing changes for it, except for the age of OQ-004.
- **Evidence:** REPOSITORY-CONFIRMED: today the checks are in two places, `QuietSet` and `Snapshot.MatchesRule`. A limit for "urgent" does not exist yet, only the word on the pages in `FindingViews`.
- **Revisit trigger:** None.

#### DEC-003: One record with optional fields
- **Status:** proposed
- **Context:** The form and the database need the same shape.
- **Options considered:** A list of typed conditions, or one record with a field for each kind.
- **Selected option:** One `sealed record` in which a field that is not set asks nothing.
- **Rationale:** It is what the form shows, and nobody can add the same condition twice.
- **Consequences:** Each field is there once. Several values are allowed inside a field, such as `deb` or `rpm`.
- **Evidence:** INFERRED.
- **Revisit trigger:** DEC-001 changes.

#### DEC-004: JSON that refuses what it does not know
- **Status:** proposed
- **Context:** Something that is dropped in silence makes a rule match more, for example after going back to an older version of the hub.
- **Options considered:** One column for each field, the JSON mapping of EF Core, or a `jsonb` column that the hub reads itself.
- **Selected option:** One `jsonb` column with **everything that narrows a rule**: conditions, products and last day. It is read with `System.Text.Json` in its strict configuration, with names only for the severity.
- **Rationale:** An older hub does not see a new column and would ignore it. By default unknown fields in JSON are ignored too, and `JsonUnmappedMemberHandling.Disallow` makes them an error. [EXTERNALLY-VERIFIED: page about unknown members] That alone still accepts a field that is there twice and a number for a severity. [INFERRED: tried on .NET 11] So the hub also refuses those, and empty lists. `jsonb` keeps only the last of two equal fields [INFERRED: tried on PostgreSQL 18], so the request that saves a rule is read with the same strictness. One check is used for saving and for reading.
- **Consequences:** Name, reason and mode stay normal columns, because they make no rule match more. Nothing can search inside the rules in SQL, and nothing needs to.
- **Evidence:** The pages of System.Text.Json and Npgsql in section 8.
- **Revisit trigger:** Somebody has to search for conditions in the database.

#### DEC-005: Patterns with a star, no regular expressions
- **Status:** proposed
- **Context:** Names such as `linux-*` are needed, and a regular expression can be slow or wrong.
- **Options considered:** Regular expressions, a package for patterns, a method of .NET.
- **Selected option:** `FileSystemName.MatchesSimpleExpression`, which knows `*` and `?`. [EXTERNALLY-VERIFIED: its reference page]
- **Rationale:** It is part of .NET, and everybody knows these signs.
- **Consequences:** A pattern without a letter or digit is refused, because it asks nothing. `?*` would match every name.
- **Evidence:** Reference page.
- **Revisit trigger:** None.

## 16. Proposed solution / execution design

```mermaid
flowchart LR
  finding["A finding"] --> before{"Held completely by a decision,<br/>false alarm or exception?"}
  before -- "yes" --> held["As today"]
  before -- "no" --> limits{"Limits<br/>in the code"}
  limits -- "urgent, attacked<br/>or not known" --> open["Open"]
  limits -- "fine" --> rules{"Does a rule match?"}
  rules -- "no" --> open
  rules -- "one that is on" --> aside["Set aside,<br/>with the names of the rules"]
  rules -- "only some that count" --> counted["Open, and counted"]
```

```csharp
/// <summary>Everything that narrows a rule. An older hub refuses what it does not know here.</summary>
internal sealed record RuleScope
{
    public required Severity HighestSeverity { get; init; }

    /// <summary>In percent, as people write it. Null asks nothing.</summary>
    public double? LikelihoodBelowPercent { get; init; }

    public IReadOnlyList<string>? ComponentTypes { get; init; }

    public IReadOnlyList<string>? ComponentNames { get; init; }

    public required bool IsEverywhere { get; init; }

    public IReadOnlyList<ProductName>? Products { get; init; }

    public DateOnly? LastDay { get; init; }
}
```

- **Limits:** one class has all of them. It takes over the checks of `QuietSet` and `Snapshot.MatchesRule`, and adds "urgent". The built-in rule uses it too.
- **Worst values:** `LinkedNumbers` asks one record at a time today. For "urgent" it also has to give the worst severity and the highest likelihood of a group.
- **Matching:** a class without database and clock gets the findings, the rules and the day, and returns the rules for each finding. It runs once for each reading, as the built-in rule does.
- **Several rules:** `Snapshot` has one mode for the one rule today. It gets two lists instead, "set aside" and "would be set aside".
- **Hourly look:** `KeepAttacksAsync` asks whether any rule counts or is on, not only the built-in one.
- **Preview:** the same class, with the rule of the form, on the reading that the hub already has. It asks the plugins nothing.
- **Changes:** a row has a version, as PostgreSQL gives with `xmin`. The rule and the audit log are written in one transaction, as today.

## 17. Implementation impact map

- **CONFIRMED** — `src/Hub/Rules/QuietSet.cs`, `src/Hub/Reading/Snapshot.cs` — the limits move out, and several rules come in
- **CONFIRMED** — `src/Hub/Reading/LinkedNumbers.cs` — the worst values of a group
- **CONFIRMED** — `src/Hub/Decisions/DecisionReader.cs` — reads all rules, and when the hourly look for attacks runs
- **CONFIRMED** — `src/Hub/Reading/HubReader.cs` — the age of a kept answer, if OQ-004 is a yes
- **CONFIRMED** — `src/Hub/Decisions/DecisionService.cs` — asks `QuietSet` what attackers used once
- **CONFIRMED** — `src/Hub/SignIn/AuditLog.cs` and the page of the audit log — keep and show "before" and "after" without shortening them
- **CONFIRMED** — `src/Hub/Views/BuildView.cs` and the table of components — the reason on the page of a build
- **CONFIRMED** — `src/Hub/Rules/RuleApi.cs`, `src/Hub/Rules/RuleService.cs` — create, change, delete, preview
- **CONFIRMED** — `src/Hub/Storage/VardhallDbContext.cs`, `src/Hub/Storage/AuditEntry.cs` and a migration — a table for the rules, and room for "before" and "after" in the audit log, which keeps 300 characters today
- **CONFIRMED** — `src/Hub/Views/FindingViews.cs` — shares the numbers for "urgent" with the limit, and gives the names of the rules
- **CONFIRMED** — the views of the overview and the rules, and the contracts of the pages — two numbers instead of one mode
- **CONFIRMED** — `src/Web.Client/Pages/RulesPage.razor`, `FindingPage.razor`, `FindingsPage.razor` — the form, and the reason of the rule instead of the fixed text about low risk
- **CONFIRMED** — `docs/wiki/Web-UI.md`, `docs/wiki/Sign-in.md` — the rules and who may change them
- **LIKELY** — `Directory.Packages.props` — no change

## 18. Execution plan

Each slice is one pull request, in this order.

### Slice 1: The limits in one place
- **Deliverables:** The class with the limits, used by the built-in rule. Nothing changes for anybody, except for the age of OQ-004.
- **Dependencies:** OQ-001, OQ-004.
- **Requirements covered:** FR-003, for the built-in rule
- **Acceptance criteria covered:** AC-006, for the built-in rule
- **Tests/validation:** The tests of the built-in rule stay as they are and pass. New tests ask the limits directly.
- **Exit conditions:** The same findings are set aside as before.

### Slice 2: Rules that only count
- **Deliverables:** Table, matching, form, preview, last day, audit log, hourly look. Nobody can turn a rule on yet.
- **Dependencies:** Slice 1, OQ-002.
- **Requirements covered:** FR-001, FR-002, FR-003, FR-005, FR-006, FR-007, FR-009, FR-010, FR-011, FR-012, NFR-001 to NFR-005
- **Acceptance criteria covered:** AC-001 to AC-007, AC-009, AC-010, AC-011, AC-013 to AC-018, all without turning a rule on. "Stays open" and "not set aside" mean here that the finding is **not counted** as "would be set aside", because everything is open anyway
- **Tests/validation:** Section 19, and the measurement.
- **Rollback/containment:** Nothing to contain, because everything stays open.

### Slice 3: Turn a rule on
- **Deliverables:** The mode "on", and the name and reason of the rule wherever a line is set aside.
- **Dependencies:** Slice 2, OQ-003.
- **Requirements covered:** FR-001, FR-003, FR-004, FR-008, FR-009, FR-010, FR-011, NFR-001, NFR-005
- **Acceptance criteria covered:** AC-002 to AC-008, AC-010 to AC-015, AC-017 and AC-018, all with rules that are on
- **Tests/validation:** The tests of the limits run again with rules that are on.
- **Rollback/containment:** Turn the rules off. Everything is open at the next reading.

## 19. Test and validation plan

- **Matching:** tests without a host, one for each condition with yes, no and a missing value, and one with the rules in another order (NFR-002).
- **Limits:** one test tries every kind of condition against each limit, so a new condition cannot be forgotten.
- **Hub:** tests with the invented sources for groups, totals, products, a source that does not answer or is too old, two linked numbers, two modes, and an attack that nobody saw on a page.
- **Database:** tests with PostgreSQL for the log, two people and a rule that cannot be read.
- **Pages:** tests of the form, the preview and the messages.
- **Input:** tests of the maximum lengths and numbers, and of patterns that would be dangerous as regular expressions (NFR-003, NFR-004).
- **By hand:** create, preview and turn on a rule in a browser, with the keyboard only.

## 20. Failure modes and recovery

#### FM-001: A rule matches too much
- **Condition:** Somebody writes a pattern that is too wide.
- **Detection:** The preview, and the count of the rule.
- **Required behavior:** The limits hold, so what is urgent stays open.
- **Recovery or rollback:** Turn the rule off. Nothing is stored in the lines, so nothing has to be repaired.
- **Logging and evidence:** The audit log says who and when.

#### FM-002: A rule cannot be read
- **Condition:** The database has a condition that this version does not know, for example after going back to an older version.
- **Detection:** The strict reader.
- **Required behavior:** The rule matches nothing, and the pages say so.
- **Operator action:** Update the hub, or delete the rule. Deleting works also when the rule cannot be read.

#### FM-003: The rules cannot be read at all
- **Condition:** The database does not answer.
- **Detection:** The reading fails.
- **Required behavior:** The page fails with a message, as today. Decisions are in the same database, so a page without them would be wrong too.
- **Retry policy:** The next reading tries again.

#### FM-004: A source loses its values
- **Condition:** The likelihood or the list of what attackers use is gone.
- **Detection:** The values are missing.
- **Required behavior:** The lines come back as open, and the page of the rules counts them as "not known".

## 21. Security, privacy, and permissions

- Editors and administrators change rules, as they do with the built-in one (`Access.Decide`). [REPOSITORY-CONFIRMED: `RuleApi`]
- Everybody who can see the pages sees rules and reasons, so the form says that no secrets belong there.
- An editor could hide work on purpose. The limits, the audit log and the filter "Set aside by a rule" make that visible. OQ-003 asks if a second person is needed.
- Texts of rules are shown as text, never as HTML.

## 22. Observability and auditability

The page of the rules shows for each rule the mode, the counts, what stays open because a value is not known, and who changed it. The audit log keeps every change, as long as it keeps everything else.

## 23. Risks and mitigations

| Risk | Mitigation |
| --- | --- |
| People stop looking at what is set aside | "Set aside" never means "not affected", the number is always on the page, and a rule can have a last day |
| Many rules that nobody understands | The reason is required, and each rule shows what it matches. One that matches nothing says so |
| A new condition treats "not known" as yes | The limits run first, and one test covers all conditions |
| A rule holds what nobody expected, months later | Medium at most unless somebody chose more, never what is urgent, and the form says that new vulnerabilities match too |
| The fixed list is too small | DEC-001 says when to look again |

## 24. Rollout plan and promotion gates

### Phase: Only count
- **Entry criteria:** Slice 2 is released.
- **Enabled behavior:** Rules exist and count.
- **Affected scope:** No line changes.
- **Validation evidence:** Somebody looked at the lines that each rule matches.
- **Abort criteria:** A line that is urgent or used by attackers is counted.
- **Exit criteria:** Each rule was looked at by the person who turns it on.
- **Approver/decision owner:** The team that uses the hub.

### Phase: On
- **Entry criteria:** Slice 3 is released, and the phase before ended for this rule.
- **Enabled behavior:** Its lines are set aside.
- **Affected scope:** The products of the rule.
- **Monitoring:** Its count on the page of the rules.
- **Abort criteria:** The same as before. Then turn the rule off.
- **Exit criteria:** None, it stays on until its last day or until somebody turns it off.

## 25. Definition of Ready

- [ ] OQ-001 to OQ-004 are answered
- [x] Requirements have acceptance criteria
- [x] The code that changes was read

## 26. Definition of Done

- [ ] All acceptance criteria have a test, or a note about how they were checked by hand
- [ ] The speed was measured
- [ ] A review found no open defect
- [ ] The wiki describes the rules, the limits and what "set aside" means

## 27. Open questions and decisions required

#### OQ-001
- **Question:** May a rule of your own set aside what the pages call urgent?
- **Why it matters:** It is the difference between "less noise" and "hidden".
- **Affects:** FR-003, AC-005
- **Blocks:** implementation
- **Needed from:** The owner of the product.
- **Provisional assumption:** PROPOSED: no, never. High and critical ones that are not urgent are allowed when somebody chose that severity in the rule.

#### OQ-002
- **Question:** Do rules have to count for single environments?
- **Why it matters:** The same build can be in two environments. It would be set aside in one and open in the other, which makes every total harder to understand.
- **Affects:** FR-006
- **Blocks:** implementation
- **Needed from:** The owner of the product.
- **Provisional assumption:** PROPOSED: no. Products are enough at first, and exceptions already work for environments.

#### OQ-003
- **Question:** May the person who wrote a rule turn it on, or does a second person have to do it?
- **Why it matters:** A second person finds mistakes, but small teams may not have one.
- **Affects:** FR-004, section 21
- **Blocks:** implementation
- **Needed from:** The owner of the product.
- **Provisional assumption:** PROPOSED: the same person may, because the limits hold and the log shows it.

#### OQ-004
- **Question:** How old may the last answer of a source that cannot be reached be before rules stop using it?
- **Why it matters:** Today it counts as long as it is kept, which is up to 90 days. The likelihood can rise in that time and nobody knows. An answer changes the built-in rule too.
- **Affects:** FR-003, AC-006
- **Blocks:** implementation
- **Needed from:** The owner of the product.
- **Provisional assumption:** PROPOSED: 7 days since the source last confirmed it, and only after a contact that failed. After that nothing is set aside until the source answers.

#### OQ-005
- **Question:** Is the condition "no fixed version exists" needed?
- **Why it matters:** It is useful for packages of an operating system, but the answers of the plugins do not say it for each finding.
- **Affects:** Section 10
- **Blocks:** nothing (informational)
- **Needed from:** A change of the plugin contract, in a pull request of its own.
- **Provisional assumption:** PROPOSED: later.

#### OQ-006
- **Question:** When a decision ends or is undone, may a rule set the line aside at once?
- **Why it matters:** The person who set the last day may expect to see it again. The built-in rule sets it aside today.
- **Affects:** Limit 5
- **Blocks:** nothing (informational)
- **Needed from:** The owner of the product.
- **Provisional assumption:** PROPOSED: yes, as today, because the limits still hold.

## 28. Traceability matrix

| Requirement | AC | Decision | Slice | Test |
| --- | --- | --- | --- | --- |
| FR-001 | AC-001, AC-007, AC-018 | DEC-003 | 2, 3 | Pages, database |
| FR-002 | AC-002, AC-003, AC-007 | DEC-001, DEC-005 | 2 | Matching |
| FR-003 | AC-003 to AC-006 | DEC-002 | 1, 2, 3 | Limits, hub |
| FR-004 | AC-008 | | 3 | Database |
| FR-005 | AC-006, AC-009 | | 2 | Hub, pages |
| FR-006 | AC-010 | | 2 | Hub |
| FR-007 | AC-011 | DEC-004 | 2 | Matching |
| FR-008 | AC-012 | | 3 | Hub, pages |
| FR-009 | AC-009, AC-012 | | 2, 3 | Hub |
| FR-010 | AC-013 | | 2, 3 | Database |
| FR-011 | AC-014 | | 2, 3 | Database |
| FR-012 | AC-015 | DEC-004 | 2 | Database |
| NFR-001 | AC-017 | | 2, 3 | Measurement |
| NFR-002 | AC-002 | DEC-001 | 2 | Matching |
| NFR-003 | AC-016 | DEC-001, DEC-005 | 2 | Input |
| NFR-004 | AC-016 | | 2 | Input |
| NFR-005 | AC-018 | | 2, 3 | By hand |

## 29. Change log and superseded decisions

### 2026-12-29 — First version
- **Trigger:** The owner of the product asked for a specification.
- **Impact:** None before it.

## 30. Source-request traceability

The owner asked on 2026-12-29 for a specification of "the custom rule engine", how to build it, and with which technology. Sections 14 to 16 answer the last two.
