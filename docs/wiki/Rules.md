# Rules

A rule sets many vulnerabilities aside at once, or marks them as urgent. The page "Rules" has them all.

| Setting | What happens |
| --- | --- |
| Off | Nothing |
| Only count | Everything stays open, and the page shows what the rule would do. **Start with this** |
| On | What it sets aside leaves the open list and the numbers. What it marks as urgent comes first |

An editor can write rules and let them count. **Only an administrator can turn one on,** and change, turn off or delete one that is on.

## What counts for every rule

- **"Set aside" means "not urgent", and never "not affected".** No rule knows whether the code is used
- **No rule sets aside what attackers use or used once, what is urgent, or what is not known.** Nobody can turn this off
- When sources differ, the worst value decides
- When a source never answered, or not for 7 days ([by default](Limits.md)), no rule sets anything aside, and the page says so
- **Urgent always wins** over setting aside
- A decision, a false alarm and an exception come first
- Rules are worked out at each reading, so a vulnerability is open again by itself when something about it changes
- The search, the page of a build and `vardhall affected` still show what is set aside

## The rule for low risk

This rule is built in, and off at first. It sets aside what has a low or medium severity, a [likelihood](Web-UI.md#what-the-words-mean) below 1 % ([by default](Limits.md)), and is not known to be used by attackers. Without the
EPSS scores or the list of known exploited vulnerabilities (KEV), it sets nothing aside.

## Rules of your own

- The conditions are the severity, the likelihood, the kind of component, such as `deb`, and its name, such as `linux-*`. All of them have to be true
- A rule counts everywhere, or only for some products. An application and the container that ships it are two products
- "Show what it matches" gives the number before anything is saved. New vulnerabilities will match too
- When the conditions of a rule that sets aside change, it only counts again. One that marks as urgent stays on
- Before you turn off or delete one that marks as urgent, look at how many vulnerabilities other rules would then set aside. The page says it
- Everybody who can sign in sees the rules, so write no secrets there
- There can be 200 rules

**Before you go back to an older version of Vardhall, turn off every rule that sets aside,** the one for low risk first. An older version may not know a rule completely, and then does not use it.

## Rules in files

"Save all rules of your own as a file" and "Add rules from a file" move rules between installations. Added rules only count, whatever the file says.

To deploy rules, start the hub with `--rules-directory <directory>`. Every minute, Vardhall adds, changes and **deletes** rules until they are the same as in all files there that end with `.json`:

```json
{
  "format": 1,
  "rules": [
    {
      "name": "Kernel headers",
      "reason": "No kernel runs in a container",
      "mode": "Count",
      "rule": { "effect": "SetAside", "highestSeverity": "Medium", "componentTypes": ["deb"], "componentNames": ["linux-*"], "isEverywhere": true }
    }
  ]
}
```

- **`mode` can be `On`, `Count` or `Off`,** and without it a rule only counts. So whoever can change the files can turn a rule on, without being an administrator. Mount the directory read-only, and try a new rule with
  `Count` first
- **Everything or nothing.** With one mistake, or without any file, all rules stay as they are, and the pages say so. For no rules at all, write a file with an empty list
- A rule is found by its name, so a new name is a new rule. It is deleted when it is missing two times in a row
- A rule from a file cannot be changed on the page, and the files never touch a rule from the page. When you move one into a file, delete it on the page
- Hubs that use the same database need the same files
- All files together can have 10 MB. Files that start with a dot, and directories inside, are left out

| Field of `rule` | Values |
| --- | --- |
| `effect` | `SetAside` or `Urgent` |
| `highestSeverity` | Only to set aside, and required there: `Low`, `Medium`, `High` or `Critical` |
| `lowestSeverity` | Only to mark as urgent |
| `likelihoodBelowPercent` | Only to set aside, such as `0.5`. Less than 20, whatever the [limit](Limits.md) for urgent ones is. What is urgent stays open anyway |
| `likelihoodFromPercent` | Only to mark as urgent. Less than 20 |
| `componentTypes`, `componentNames` | Lists, such as `["deb"]` and `["linux-*"]` |
| `isEverywhere` | `true`, or `false` together with `products` |
| `products` | Such as `[{ "kind": "Container", "name": "registry.example/shop" }]`. The kinds are `Application`, `Container`, `Cluster` and `Vm` |
| `lastDay` | Such as `"2027-01-31"`, in UTC |
