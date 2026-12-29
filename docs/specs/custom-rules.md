---
title: Rules of your own
summary: >
  Lets a team write its own rules that set vulnerabilities aside as "not urgent" or mark them as urgent, without a rule ever being able to hide what is urgent, used by attackers or not known.
status: OPEN
related: []
supersedes: []
---

# Rules of your own

Lets a team write its own rules that set vulnerabilities aside as "not urgent" or mark them as urgent, without a rule ever being able to hide what is urgent, used by attackers or not known.

All four slices of section 18 are built: the limits, rules that only count, turning a rule on, and rules in files.

An administrator can change some numbers of this document, such as the likelihood of 10 % and the age of 7 days. They are the defaults of the [limits](../wiki/Limits.md) `urgent-likelihood-percent`, `urgent-likelihood-severe-percent`, `low-risk-likelihood-percent` and `rule-source-age-days`, and the rules read them from there. A rule in a file is accepted with less than 20 %, the highest value of the first limit. So a limit that somebody lowers cannot stop the next start, and a saved file can be added again. What is urgent stays open anyway.

## 1. Metadata

```yaml
profile: high-risk
mode: create
owner: TBD
stakeholders: [editors, administrators, readers of the pages]
target_repositories: [vardhall]
affected_systems: [hub, web pages, database]
implementation_readiness: ready
risk_level: high
blocking_decisions: []
related_issues: []
```

The profile is high-risk because a wrong rule could hide a vulnerability that matters.

The labels in square brackets say how something is known. `REPOSITORY-CONFIRMED` was read in the code of `main` after #77. `EXTERNALLY-VERIFIED` was read on the page that is named, on 2026-12-29.

## 2. Executive feature summary

Vardhall has one built-in rule, "low risk". A team that wants another one, such as "kernel headers in our images are not urgent", has to decide about each line by hand.

With this feature an editor fills in a form: which vulnerabilities, for which products, why, and until when. The rule first only counts, and the page shows what it would set aside. Then an administrator turns it on. A rule can also do the opposite and mark something harmless as urgent, because it matters to this team.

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
| Editor | Writes a rule once instead of the same decision many times |
| Administrator | Looks at what a rule matches, and turns it on |
| Reader | Sees which rule holds a line, why, and who wrote it |
| Auditor | Sees who changed which rule, from what to what |
| Whoever runs Vardhall | Nothing new to install |

## 5. Goals

- A team can say "not urgent" or "urgent" for a whole group of vulnerabilities, with a reason.
- Everybody can see what a rule does before it counts.
- Rules can be deployed as files, in the same way as the rest of an installation.
- No rule can hide what is urgent, used by attackers or not known.

## 6. Non-goals

- A rule never says "not affected". Only a person decides that.
- No rules about the end of support, uploads or environments that are old.
- No rule that changes a severity, sends a message or stops a delivery.
- No scripts, and no language that somebody has to learn.
- No download of rules from the internet.
- Not in the first version: copying a rule, CVE numbers as a condition (a decision does that already), and single environments.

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
| **Condition** | One question about a finding. FR-002 says what counts when a value is not known |
| **Rule** | Name, reason, effect, conditions, products, last day, mode |
| **Limits** | What always holds, whatever a rule says |
| **Set aside** | Not urgent. It leaves the open ones and has its own filter |
| **Marked as urgent** | Shown and counted as urgent, with the name of the rule |
| **Would be set aside, would be urgent** | The same for a rule that only counts. Nothing changes |
| **Product** | What the builds of one name and kind have in common (`ProductKey`), as for decisions. An application and the container that ships it are two products |

A rule matches a finding only when **every** condition says yes.

### What a rule does

A rule has exactly one effect. [USER-CONFIRMED: the owner, 2026-12-29]

- **Set aside:** what matches is not urgent.
- **Mark as urgent:** what matches is urgent, however low its severity is. Example: everything from low on in the package that handles the passwords.

**Urgent always wins.** What a rule that is on marks as urgent, no other rule sets aside, the built-in one included. A rule that only counts protects nothing.

### Conditions of the first version

| Condition | To set aside | To mark as urgent |
| --- | --- | --- |
| Severity | **At most, always there.** The form starts with medium. High or critical has to be chosen | At least low, medium, high or critical. Optional. "At least low" as the only condition is refused, because it asks nearly nothing |
| Likelihood (EPSS) | Below a value above 0 and less than 10 %. From 10 % on everything is urgent, so more would ask nothing | From a value above 0 and less than 10 %. Optional |
| Kind of component, such as `deb` or `nuget` | One of a list. A component without a package URL has no kind, so it does not match | The same |
| Name of the component, such as `linux-*` | One of a list. The name with its group. A pattern needs at least one letter or digit | The same |

To set aside, at least one of the last three is required. To mark as urgent, at least one of the four. All of these are in the data today. [REPOSITORY-CONFIRMED: `Finding`, `Vulnerability`, `ComponentName`] "No fixed version exists" is not, see OQ-005.

### Limits that no rule can change

The first four are about setting aside. Marking as urgent hides nothing, so it needs none of them.

1. No rule sets aside what attackers use, or used once. Vardhall looks for that every hour while any rule counts or is on.
2. No rule sets aside what is urgent, also when only another rule that is on says so. [USER-CONFIRMED: the owner, 2026-12-29]
3. No rule sets aside what is not known: the severity, the likelihood, or whether attackers use it.
4. No rule sets aside anything in a build that a source did not look at, while a source never answered, or while it cannot be reached and its last answer is too old. Every failed contact for the builds or the vulnerabilities counts as "cannot be reached", also the question whether the plugin works. [PROPOSED: not one for support dates or fixes, because no rule needs them] The limit is **7 days** since the source last confirmed it. [USER-CONFIRMED: the owner, 2026-12-29]
5. A decision and a false alarm come before every rule. So does an exception, in the environments where it counts. In the others the rule counts, as today. A rule that marks as urgent opens nothing that they hold. [USER-CONFIRMED: the owner, 2026-12-29]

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
| `linux-libc-dev`, low, 0.1 %, and another rule marks `linux-libc-dev` as urgent | Open and urgent | Urgent wins |

## 11. Functional requirements

#### FR-001: Write a rule
- **Behavior:** An editor creates, changes and deletes rules in a form. A name, a reason, an effect and the conditions that section 10 asks for are required.
- **Actor/trigger:** Editor or administrator. A rule that is on, only an administrator, see FR-014.
- **Expected outcome:** The rule is stored and listed with who changed it last.
- **Error behavior:** What is not valid is refused with a sentence next to the field, and nothing is stored. This includes a condition that asks nothing, such as the pattern `*`, and a request with an unknown field or a field that is there twice.

#### FR-002: Match a finding
- **Behavior:** A rule matches when every condition says yes. The severity and the likelihood are the worst of all linked records.
- **Actor/trigger:** Every reading of the hub.
- **Expected outcome:** To set aside, a missing value counts as no, as section 10 says. To mark as urgent, the worst value that is known decides, and it is only a no when no record gives one.

#### FR-003: Keep the limits
- **Behavior:** The limits of section 10 are checked before any rule sets something aside, and are the same for every such rule, the built-in one included.
- **Actor/trigger:** Every reading of the hub, and the hourly look for attacks.
- **Expected outcome:** Nothing in a rule can turn a limit off.

#### FR-004: Count first
- **Behavior:** A new rule only counts. Each change of a rule that sets aside, except the one of the name or the reason, sets it back to only count. A rule that is on and marks as urgent stays on when an administrator changes it, because going back would hide what it protects. The effect of a stored rule cannot be changed. Who wants the other one makes a new rule.
- **Actor/trigger:** Saving a rule.
- **Expected outcome:** Only a separate click of an administrator turns a rule on. A rule from a file is the exception, see FR-017.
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
- **Expected outcome:** Before somebody changes, ends, turns off or deletes a rule that marks as urgent, the page says how many lines other rules would then set aside. This comes with Slice 3, because a rule that only counts protects nothing.

#### FR-008: Say why a line is set aside
- **Behavior:** The page of the vulnerability and the list name every rule that is on and holds it, with the reason of that rule.
- **Expected outcome:** No text of the built-in rule appears for another rule.

#### FR-009: Count rules one by one
- **Behavior:** The number of a rule is what it matches and what no decision, false alarm or exception holds completely. What an exception holds only in some environments is included. A line that two rules match is in both numbers, and once in the total.
- **Expected outcome:** "Set aside" and "would be set aside" are never added together, and neither are "urgent" and "would be urgent". The pages show them as different things.

#### FR-010: Record every change
- **Behavior:** The audit log gets who created, changed, turned on, turned off or deleted a rule, with the whole rule before and after.
- **Expected outcome:** Nothing is shortened. A change that cannot be recorded is not made.

#### FR-011: Refuse old changes
- **Behavior:** Every change names the version of the rule that the person saw, also turning it on and deleting it. When it is not the newest, the change is refused and the new state is shown.

#### FR-012: Turn off what cannot be read
- **Behavior:** A stored rule that this version does not know completely, or would not accept in the form, matches nothing, and the pages say so.
- **Expected outcome:** What is unknown is never left out, because the rule would then match more. While a rule that is on cannot be read, no rule sets anything aside, because the unread one could say that it is urgent.

#### FR-013: Mark as urgent
- **Behavior:** What a rule with this effect matches is shown, filtered, sorted and counted as urgent, and the pages name the rule and its reason.
- **Actor/trigger:** Every reading of the hub, while the rule is on.
- **Expected outcome:** Severity and likelihood keep their real values. The mark counts only for open findings. What the pages call urgent without a rule stays as today.
- **Provenance:** USER-CONFIRMED: the owner, 2026-12-29.

#### FR-014: Only an administrator turns rules on
- **Behavior:** Only an administrator turns a rule on, and only an administrator changes, turns off or deletes one that is on. This is true for the built-in rule too. An editor does everything else. The exception is a rule from a file, see FR-017.
- **Actor/trigger:** Each request to change a rule.
- **Expected outcome:** An update of the hub leaves a rule on that is on already.
- **Error behavior:** The page tells an editor that an administrator has to do it, instead of showing a button that fails.
- **Provenance:** USER-CONFIRMED for turning on: the owner, 2026-12-29. PROPOSED for the rest, because turning off a rule for urgent ones makes them less visible.

#### FR-015: Save and add rules as a file
- **Behavior:** Whoever can read the rules can save all of them as one JSON file. An editor adds the rules of a file that are not there yet, which means that no rule has the same name, reason and conditions.
- **Actor/trigger:** A person on the page of the rules.
- **Expected outcome:** Added rules only count, as every new rule (FR-004). A rule that this version cannot use is in the saved file as it is stored.
- **Error behavior:** One mistake, or more rules than NFR-004 allows, refuses the whole file, and the answer names the rule.
- **Provenance:** USER-CONFIRMED: the owner asked for it, 2026-12-29. PROPOSED: the details.

#### FR-016: Follow a directory
- **Behavior:** With the option `--rules-directory`, the hub makes the rules that came from files the same as the files: it adds, changes and deletes them. It looks when it starts and every minute. A rule is found again by its name. It deletes a rule only when it is missing in two looks in a row, because files can be copied one after the other.
- **Actor/trigger:** The hub, without a person.
- **Expected outcome:** A rule that a person wrote is never touched. The page names the file of a rule, and refuses to change, turn on or delete it. A rule whose name, reason or conditions somebody changed while the hub had no directory belongs to the page from then on. The file then adds its own rule beside it. One that was only turned on or off still belongs to its file. The audit log has each change, by "Vardhall".
- **Error behavior:** Everything or nothing. While one file cannot be used, or the directory is missing or has no `.json` file, or reading does not end within two minutes, no rule changes, and every page with vulnerabilities says so. The files are read twice and used only when both are the same. An empty directory is refused, because a volume that is missing looks the same.
- **Provenance:** USER-CONFIRMED: the owner asked for it, 2026-12-29. PROPOSED: the details.

#### FR-017: A file says whether its rule is on
- **Behavior:** The `mode` of a rule in the directory counts at once: on, only counting or off. Without one, the rule only counts. The page does not change it. This is an exception from FR-004 and FR-014 for these rules only. An imported file (FR-015) turns nothing on.
- **Actor/trigger:** Whoever deploys the hub and its files.
- **Expected outcome:** Rules can be deployed without anybody on a page. The limits of FR-003 hold for them too.
- **Provenance:** USER-CONFIRMED: the owner, 2026-12-29. The directory comes with the deployment of the container, so whoever fills it is trusted.

## 12. Non-functional requirements

#### NFR-001: Speed
- **Requirement:** The rules must not make the pages noticeably slower.
- **Measured in Slice 2:** 100,000 findings in 500 builds, with 3,000 components and 4,000 vulnerabilities, all invented, on a normal PC. Without rules the limits took under 0.1 seconds, 10 rules 0.3 to 0.4 seconds, 100 rules 0.4 to 0.7, and 200 rules 0.5 to 1.0. The higher numbers are for rules that each have another likelihood. Only the page of the rules and the preview pay for it while rules only count.
- **Measured in Slice 3:** The same amount of data and as many rules, all on, a quarter of them for urgent ones, each with another likelihood. The first page after a new reading or a change of a rule takes longer once: 0.4 to 0.5 seconds without own rules, 0.5 to 0.6 with 10, 0.9 to 1.0 with 100, and 1.3 to 1.4 with 200. So 100 rules add about 0.5 seconds. Every other page takes less than 0.05 seconds for the rules.
- **Target:** At most 1 second for 100 rules on such data. [USER-CONFIRMED: the owner, 2026-12-29]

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
A rule to set aside without a second condition, a rule to mark as urgent without any condition or only with "at least low", and a rule with the pattern `*` or `?*`, or with a likelihood of 10 % or more is refused. So is one that mixes the conditions of the two effects, and nothing is stored. The same is true for a request with an unknown field, or a field that is there twice.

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
Given a rule that sets aside is on, when somebody changes its pattern, then it only counts, and what no other rule holds is open. A rule that marks as urgent stays on after the same change. A request that changes the effect of a rule is refused.

#### AC-009: The preview is right
Traces to: FR-005, FR-009
The number in the form is the same as the number on the page after the rule was saved, for the same reading.

#### AC-010: Another product
Traces to: FR-006
A rule for application A leaves the same component open in application B, in a container that both use, and in a container with the same short name from another registry.

#### AC-011: The day after
Traces to: FR-007
On its last day a rule still matches. On the next day in UTC, what no other rule holds is open without anybody doing something. For a rule that marks as urgent, the page said before how many lines another rule would set aside.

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
A stored rule with an unknown condition, an unknown limit such as an environment, a number or an unknown name instead of a severity or an effect, an empty list, the pattern `*`, or with both or neither of everywhere and products matches nothing, and a notice names it. If it is on, no other rule sets anything aside.

#### AC-016: Limits of the input
Traces to: NFR-003, NFR-004
One more than each maximum is refused. The pattern `(a+)+` matches only a component with this name.

#### AC-017: Speed
Traces to: NFR-001
The measurement is in the pull request of Slice 2, and later slices stay within the target that was agreed.

#### AC-018: Keyboard and permissions
Traces to: FR-001, NFR-005
A rule can be created, and turned on, with the keyboard alone. A viewer sees the rules, and each request of a viewer to change one is refused.

#### AC-019: Something small is urgent
Traces to: FR-013
Given a rule marks `login-*` as urgent and another one sets `login-*` aside, both on, when a low vulnerability with 0.1 % is found in `login-forms`, then it is open, in the filter and the number of urgent ones, and names the first rule. Its severity is still low. The built-in rule does not set it aside either.

#### AC-020: A decision stays
Traces to: FR-013
A finding that a person decided about stays decided when a rule marks it as urgent.

#### AC-021: Who may do what
Traces to: FR-014
An editor creates a rule and sets it to only count. Each request of the editor to turn it on is refused, also for the built-in rule. After an administrator turned it on, each request of the editor to change, turn off or delete it is refused.

#### AC-022: Would be urgent
Traces to: FR-009, FR-013
Given a rule that only counts would mark a line as urgent, then the page of the rules counts it, the line is not urgent, and another rule can still set it aside.

#### AC-023: A source that does not say the severity
Traces to: FR-002, FR-013
Given one source says high and a linked record has no severity, then a rule for "at least high" marks the line as urgent, and no rule sets it aside.

#### AC-024: From one hub to another
Traces to: FR-015
The saved file of one hub adds the same rules to another one, all only counting. Adding it again adds nothing. A file with one mistake adds nothing, and a viewer adds nothing.

#### AC-025: The files decide
Traces to: FR-016
Given two files with three rules and one rule from the page, when one file is deleted and the other one gets an empty list, then after two looks only the rule from the page is left. A rule that moves to another file stays on. Reading the same files again changes nothing and writes nothing into the audit log.

#### AC-026: Files that cannot be used
Traces to: FR-016
Given a rule from a file is on, when the directory is missing or empty, or a file is not complete, has an unknown field, another format, or a name that is there twice, then every rule stays as it is, and each page with vulnerabilities has a notice. After the files are right again, the notice is gone.

#### AC-027: The file turns it on
Traces to: FR-017
Given a file says "On", then the rule is on after the next look, and an administrator cannot turn it off on the page. When the file says no mode, the rule only counts.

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
- **Selected option:** One check before all rules that set aside, used by the built-in rule too.
- **Rationale:** There is no priority to get wrong, and one place to test.
- **Consequences:** "Low risk" keeps its own stricter conditions. Everything that it matches is below "urgent", so nothing changes for it, except for the limit of 7 days and who may turn it on.
- **Evidence:** REPOSITORY-CONFIRMED: before Slice 1 the checks were in two places, `QuietSet` and `Snapshot.MatchesRule`. There was no limit for "urgent", only the word on the pages in `FindingViews`.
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
- **Selected option:** One `jsonb` column with **everything that says what a rule does**: effect, conditions, products and last day. It is read with `System.Text.Json` in its strict configuration, with names only for the severity and the effect.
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

#### DEC-006: Two effects, and urgent wins
- **Status:** accepted
- **Context:** Something harmless in general can matter to one team.
- **Options considered:** Changing the severity, a number for the priority of each rule, or a second effect.
- **Selected option:** A second effect, checked before everything that sets aside.
- **Rationale:** The severity stays what the source says. Without priorities, the order of the rules has no meaning.
- **Consequences:** Two rules that are on can disagree, and the result is always the one that shows more. The end of a rule that marks as urgent can make another one count, so FR-004 and FR-007 treat the two effects differently.
- **Evidence:** USER-CONFIRMED: the owner, 2026-12-29, for the effect.
- **Revisit trigger:** None.

#### DEC-007: The roles that exist
- **Status:** accepted
- **Context:** An administrator has to turn rules on.
- **Options considered:** A new role only for rules, or the role that exists.
- **Selected option:** The administrator that exists.
- **Rationale:** There are three roles already, and a fourth one would need its own place in the accounts.
- **Consequences:** Who turns on rules also manages accounts and keys.
- **Evidence:** USER-CONFIRMED: the owner, 2026-12-29. REPOSITORY-CONFIRMED: `Role`, `Access`.
- **Revisit trigger:** Somebody has to turn on rules and must not manage accounts.

## 16. Proposed solution / execution design

```mermaid
flowchart LR
  finding["A finding"] --> before{"Held completely by a decision,<br/>false alarm or exception?"}
  before -- "yes" --> held["As today"]
  before -- "no" --> raised{"Does a rule that is on<br/>mark it as urgent?"}
  raised -- "yes" --> urgent["Open and urgent,<br/>with the names of the rules"]
  raised -- "no" --> limits{"Limits<br/>in the code"}
  limits -- "urgent, attacked<br/>or not known" --> open["Open"]
  limits -- "fine" --> rules{"Does a rule<br/>set it aside?"}
  rules -- "no" --> open
  rules -- "one that is on" --> aside["Set aside,<br/>with the names of the rules"]
  rules -- "only some that count" --> counted["Open, and counted"]
  open -.-> would["Also counted, when a rule<br/>that only counts would<br/>mark it as urgent"]
```

```csharp
/// <summary>Everything that says what a rule does. An older hub refuses what it does not know here.</summary>
internal sealed record RuleScope
{
    /// <summary>To set aside, or to mark as urgent.</summary>
    public required RuleEffect Effect { get; init; }

    /// <summary>Required to set aside, and refused to mark as urgent.</summary>
    public Severity? HighestSeverity { get; init; }

    /// <summary>In percent, as people write it. Only to set aside.</summary>
    public double? LikelihoodBelowPercent { get; init; }

    /// <summary>Only to mark as urgent.</summary>
    public Severity? LowestSeverity { get; init; }

    /// <summary>In percent. Only to mark as urgent.</summary>
    public double? LikelihoodFromPercent { get; init; }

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
- **Several rules:** `Snapshot` has one mode for the one rule today. It gets lists instead: "set aside", "would be set aside", "urgent by a rule" and "would be urgent".
- **Roles:** the roles exist already: viewer, editor and administrator. No new one is needed. The addresses need `Access.Decide`. Turning a rule on, and every change of one that is on, needs an administrator. That depends on the stored mode, so the hub checks it in the same transaction as the change, for the built-in rule too.
- **Hourly look:** `KeepAttacksAsync` asks whether any rule counts or is on, not only the built-in one.
- **Preview:** the same class, with the rule of the form, on the reading that the hub already has. It asks the plugins nothing.
- **Changes:** a row has a version, as PostgreSQL gives with `xmin`. The rule and the audit log are written in one transaction, as today.

## 17. Implementation impact map

- **CONFIRMED** — `src/Hub/Rules/QuietSet.cs`, `src/Hub/Reading/Snapshot.cs` — the limits move out, and several rules come in
- **CONFIRMED** — `src/Hub/Reading/LinkedNumbers.cs` — the worst values of a group
- **CONFIRMED** — `src/Hub/Decisions/DecisionReader.cs` — reads all rules, and when the hourly look for attacks runs
- **CONFIRMED** — `src/Hub/Reading/HubReader.cs` — the age of a kept answer
- **CONFIRMED** — `src/Hub/Decisions/DecisionService.cs` — asks `QuietSet` what attackers used once
- **CONFIRMED** — `src/Hub/SignIn/AuditLog.cs` and the page of the audit log — keep and show "before" and "after" without shortening them
- **CONFIRMED** — `src/Hub/Views/BuildView.cs` and the table of components — the reason on the page of a build
- **CONFIRMED** — `src/Hub/Rules/RuleApi.cs`, `src/Hub/Rules/RuleService.cs` — create, change, delete, preview
- **CONFIRMED** — `src/Hub/Storage/VardhallDbContext.cs`, `src/Hub/Storage/AuditEntry.cs` and a migration — a table for the rules, and room for "before" and "after" in the audit log, which keeps 300 characters today
- **CONFIRMED** — `src/Hub/Views/FindingViews.cs` — shares the numbers for "urgent" with the limit, knows what a rule marked, and gives the names of the rules
- **CONFIRMED** — the views of the overview and the rules, and the contracts of the pages — two numbers instead of one mode
- **CONFIRMED** — `src/Web.Client/Pages/RulesPage.razor`, `FindingPage.razor`, `FindingsPage.razor` — the form, and the reason of the rule instead of the fixed text about low risk
- **CONFIRMED** — `docs/wiki/Web-UI.md`, `docs/wiki/Sign-in.md` — the rules and who may change them
- **LIKELY** — `Directory.Packages.props` — no change

## 18. Execution plan

Each slice is one pull request, in this order.

### Slice 1: The limits in one place
- **Status:** Built. Section 3 and the evidence of DEC-002 describe the time before it.
- **Deliverables:** The class with the limits, used by the built-in rule. The limit of 7 days. Only administrators turn the built-in rule on.
- **Dependencies:** None.
- **Requirements covered:** FR-003 and FR-014, for the built-in rule
- **Acceptance criteria covered:** AC-006 and AC-021, for the built-in rule
- **Tests/validation:** The tests of the built-in rule stay as they are and pass, except for the one about who may turn it on. New tests ask the limits directly.
- **Exit conditions:** The same findings are set aside as before, while every source answers.

### Slice 2: Rules that only count
- **Status:** Built. A rule was written, counted and saved in a browser with the keyboard only (Microsoft Edge). A screen reader was not tried.
- **Deliverables:** Table, matching for both effects, form, preview, last day, audit log, hourly look. Nobody can turn a rule on yet.
- **Dependencies:** Slice 1.
- **Requirements covered:** FR-001, FR-002, FR-003, FR-005, FR-006, FR-007, FR-009, FR-010, FR-011, FR-012, FR-013, NFR-001 to NFR-005
- **Acceptance criteria covered:** AC-001 to AC-007, AC-009, AC-010, AC-011, AC-013 to AC-018, AC-022 and AC-023, all without turning a rule on. "Stays open" and "not set aside" mean here that the finding is **not counted** as "would be set aside", because everything is open anyway
- **Tests/validation:** Section 19, and the measurement.
- **Rollback/containment:** Its own rules change nothing. A stored rule that is on, because somebody went back from Slice 3, is treated as one that cannot be read, so no rule sets anything aside, the built-in one included.

### Slice 3: Turn a rule on
- **Status:** Built. Rules of both kinds were turned on in a browser with the keyboard only (Microsoft Edge), and the list, the filters and the page of a vulnerability were read afterwards. A screen reader was not tried.
- **Deliverables:** The mode "on", and the name and reason of the rule wherever a line is set aside or marked as urgent.
- **Dependencies:** Slice 2.
- **Requirements covered:** FR-001, FR-003, FR-004, FR-008, FR-009, FR-010, FR-011, FR-012, FR-013, FR-014, NFR-001, NFR-005
- **Acceptance criteria covered:** AC-002 to AC-008, AC-010 to AC-015 and AC-017 to AC-023, all with rules that are on
- **Tests/validation:** The tests of the limits run again with rules that are on.
- **Rollback/containment:** Turn off every rule that sets aside, **the built-in one first.** Then everything is open at the next reading. Do the same before going back to a hub from before Slice 2, because that one does not know the rules and the built-in one would set aside what they mark as urgent.

### Slice 4: Rules in files
- **Status:** Built.
- **Deliverables:** Saving and adding a file on the page, and the directory with its option. A column for the file of a rule.
- **Dependencies:** Slice 3.
- **Requirements covered:** FR-015, FR-016, FR-017, FR-010, FR-012, NFR-004
- **Acceptance criteria covered:** AC-024 to AC-027
- **Tests/validation:** Against a real database and a real directory.
- **Rollback/containment:** Start the hub without the option. Then the rules stay, and people change them on the page. A hub from before this slice ignores the new column. A rule from a file that somebody changes there goes back to what the file says when the newer hub is back with its directory.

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
- **Required behavior:** When it sets aside, the limits hold, so what is urgent stays open. When it marks as urgent, nothing is hidden, but the real urgent ones are harder to see.
- **Recovery or rollback:** Turn the rule off. Nothing is stored in the lines, so nothing has to be repaired.
- **Logging and evidence:** The audit log says who and when.

#### FM-002: A rule cannot be read
- **Condition:** The database has a condition that this version does not know, for example after going back to an older version.
- **Detection:** The strict reader.
- **Required behavior:** The rule matches nothing, and the pages say so. If it is on, no rule sets anything aside.
- **Operator action:** Update the hub, or delete the rule. Deleting works also when the rule cannot be read. For a rule from a file, change the file.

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

- Editors write rules, and administrators turn them on (FR-014). An editor could turn on the built-in one before Slice 1. [REPOSITORY-CONFIRMED: `RuleService` asks for the role]
- Everybody who can see the pages sees rules and reasons, so the form says that no secrets belong there.
- An editor could hide work on purpose. The limits, the audit log and the filter "Set aside by a rule" make that visible. An administrator looks at a rule before it counts. One who also wrote it can turn it on alone.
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
| A rule marks so much as urgent that nobody looks any more | The preview shows the number, "at least low" alone is refused, and an administrator looks at it first |
| The fixed list is too small | DEC-001 says when to look again |

## 24. Rollout plan and promotion gates

### Phase: Only count
- **Entry criteria:** Slice 2 is released.
- **Enabled behavior:** Rules exist and count.
- **Affected scope:** No line changes.
- **Validation evidence:** Somebody looked at the lines that each rule matches.
- **Abort criteria:** A line that is urgent or used by attackers is counted as "would be set aside".
- **Exit criteria:** An administrator looked at what the rule matches.
- **Approver/decision owner:** An administrator of the hub.

### Phase: On
- **Entry criteria:** Slice 3 is released, and the phase before ended for this rule.
- **Enabled behavior:** Its lines are set aside, or urgent.
- **Affected scope:** The products of the rule.
- **Monitoring:** Its count on the page of the rules.
- **Abort criteria:** The same as before. Then turn the rule off.
- **Exit criteria:** None, it stays on until its last day or until somebody turns it off.

## 25. Definition of Ready

- [x] OQ-001 to OQ-004 are answered
- [x] Requirements have acceptance criteria
- [x] The code that changes was read

## 26. Definition of Done

- [ ] All acceptance criteria have a test, or a note about how they were checked by hand
- [ ] The speed was measured
- [ ] A review found no open defect
- [ ] The wiki describes the rules, the limits and what "set aside" means

## 27. Open questions and decisions required

OQ-001 to OQ-004, OQ-007 and OQ-008 were answered by the owner on 2026-12-29. Nothing blocks any more.

#### OQ-001
- **Answer:** No rule sets aside what is urgent. A rule can mark something as urgent (FR-013).
- **Blocks:** nothing (answered)

#### OQ-002
- **Answer:** No rules for single environments, only for products (FR-006).
- **Blocks:** nothing (answered)

#### OQ-003
- **Answer:** An administrator turns rules on (FR-014).
- **Blocks:** nothing (answered)

#### OQ-004
- **Answer:** The last answer of a source that cannot be reached counts for 7 days (limit 4).
- **Blocks:** nothing (answered)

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

#### OQ-007
- **Question:** Does a decision, a false alarm or an exception hold against a rule that marks as urgent?
- **Why it matters:** Somebody looked at the line and decided. The rule may be newer than that.
- **Affects:** Limit 5, AC-020
- **Blocks:** nothing (answered)
- **Answer:** Yes, it holds. The person knew the case, and the rule does not. USER-CONFIRMED: the owner, 2026-12-29

#### OQ-008
- **Question:** May a file turn a rule on without an administrator on the page?
- **Why it matters:** An administrator has to turn rules on (FR-014). Whoever changes the files is not always one, but a deployment without anybody on a page is the reason for the files.
- **Affects:** FR-017
- **Blocks:** nothing (answered)
- **Answer:** Yes. The directory comes with the deployment of the container, so it is safe. USER-CONFIRMED: the owner, 2026-12-29

## 28. Traceability matrix

| Requirement | AC | Decision | Slice | Test |
| --- | --- | --- | --- | --- |
| FR-001 | AC-001, AC-007, AC-018 | DEC-003 | 2, 3 | Pages, database |
| FR-002 | AC-002, AC-003, AC-007, AC-023 | DEC-001, DEC-005 | 2 | Matching |
| FR-003 | AC-003 to AC-006 | DEC-002 | 1, 2, 3 | Limits, hub |
| FR-004 | AC-008 | | 3 | Database |
| FR-005 | AC-006, AC-009 | | 2 | Hub, pages |
| FR-006 | AC-010 | | 2 | Hub |
| FR-007 | AC-011 | DEC-004 | 2 | Matching |
| FR-008 | AC-012 | | 3 | Hub, pages |
| FR-009 | AC-009, AC-012 | | 2, 3 | Hub |
| FR-010 | AC-013 | | 2, 3 | Database |
| FR-011 | AC-014 | | 2, 3 | Database |
| FR-012 | AC-015 | DEC-004 | 2, 3 | Database |
| FR-013 | AC-019, AC-020, AC-022, AC-023 | DEC-006 | 2, 3 | Matching, hub, pages |
| FR-014 | AC-021 | DEC-007 | 1, 3 | Hub |
| FR-015 | AC-024 | | 4 | Database, pages |
| FR-016 | AC-025, AC-026 | | 4 | Database |
| FR-017 | AC-027 | DEC-007 | 4 | Database, pages |
| NFR-001 | AC-017 | | 2, 3 | Measurement |
| NFR-002 | AC-002 | DEC-001 | 2 | Matching |
| NFR-003 | AC-016 | DEC-001, DEC-005 | 2 | Input |
| NFR-004 | AC-016 | | 2 | Input |
| NFR-005 | AC-018 | | 2, 3 | By hand |

## 29. Change log and superseded decisions

### 2026-12-29 — First version
- **Trigger:** The owner of the product asked for a specification.
- **Impact:** None before it.

### 2026-12-29 — The answers of the owner
- **Trigger:** OQ-001 to OQ-004 were answered.
- **Evidence/decision received:** USER-CONFIRMED: no rule sets aside what is urgent, but a rule can mark something as urgent. No rules for single environments. An administrator turns rules on. Old answers count for 7 days.
- **Sections affected:** 2, 5, 6, 10 to 13, 15 to 18, 21, 24, 25, 27, 28
- **IDs added/modified/superseded:** FR-013, FR-014, AC-019 to AC-023, DEC-006 and DEC-007 are new. "No rule raises something" is not a non-goal any more.
- **Impact:** A rule has an effect, and the built-in rule needs an administrator too.

### 2026-12-29 — Slice 1
- **Trigger:** The limits were built, and OQ-007 was answered.
- **Evidence/decision received:** USER-CONFIRMED: a decision, a false alarm and an exception hold against a rule that marks as urgent.
- **Sections affected:** introduction, 10, 15, 18, 21, 27
- **IDs added/modified/superseded:** OQ-007 is answered.
- **Impact:** Limit 4 says which failed contacts count: those for the builds and the vulnerabilities. Nothing else in the design changes.

### 2026-12-29 — Slice 2
- **Trigger:** The rules that only count were built and measured.
- **Evidence/decision received:** The measurement in NFR-001.
- **Sections affected:** introduction, 11, 12, 18
- **IDs added/modified/superseded:** NFR-001 has numbers and a proposed target.
- **Impact:** The effect of a stored rule cannot be changed already now. Names of components are compared without upper and lower case. The rest is as designed.

### 2026-12-29 — Slice 3
- **Trigger:** Turning rules on was built.
- **Evidence/decision received:** USER-CONFIRMED: at most 1 second for 100 rules, and build it. The measurement in NFR-001.
- **Sections affected:** introduction, 12, 18
- **IDs added/modified/superseded:** The target of NFR-001 is confirmed.
- **Impact:** The rules are asked once for each reading, and again when a rule, the day or the list of known attacks changes, so a page does not wait for them. "Would be set aside" has a filter of its own beside "set aside". The rest is as designed.

### 2026-12-29 — Slice 4
- **Trigger:** The owner asked for export and import, and for a directory that adds and deletes rules, so they can be deployed.
- **Evidence/decision received:** USER-CONFIRMED: build it after Slice 3.
- **Sections affected:** introduction, 5, 6, 11, 13, 18, 25, 28
- **IDs added/modified/superseded:** FR-015 to FR-017, AC-024 to AC-027 and OQ-008 are new. Files are not a non-goal any more.
- **Impact:** A rule can have a file that decides about it. The limits stay as they are.

## 30. Source-request traceability

The owner asked on 2026-12-29 for a specification of "the custom rule engine", how to build it, and with which technology. Sections 14 to 16 answer the last two.
