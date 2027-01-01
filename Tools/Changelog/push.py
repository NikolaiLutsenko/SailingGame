#!/usr/bin/env python3
"""Update the project board from commit metadata after a push to main."""
import json
import os
import re
import subprocess
import sys

OWNER = "NikolaiLutsenko"
PROJECT = "2"
PROJECT_ID = "PVT_kwHOAcic7M4BvZr4"
STATUS = "PVTSSF_lAHOAcic7M4BvZr4zhtaCuw"
IMPACT = "PVTSSF_lAHOAcic7M4BvZr4zhtcjKc"
CHANGELOG = "PVTF_lAHOAcic7M4BvZr4zhtcjKk"
DONE = "98236657"
LEVELS = {"low": "d37ff3be", "medium": "b3be1403", "high": "e12f6844"}
RANK = {"low": 0, "medium": 1, "high": 2}
FIX = re.compile(r"(?im)^\s*(?:fix(?:e[sd])?|close[sd]?|resolve[sd]?)\s+#(\d+)\s*$")
FIELD = re.compile(r"(?im)^(impact|changelog|notify):\s*(.*?)\s*$")


def run(*args):
    result = subprocess.run(args, text=True, encoding="utf-8", capture_output=True)
    if result.returncode:
        raise RuntimeError(f"{' '.join(args[:3])}: {result.stderr.strip()}")
    return result.stdout


def gh(*args):
    return run("gh", *args)


def board_items():
    query = """query($id: ID!, $cursor: String) {
      node(id: $id) { ... on ProjectV2 {
        items(first: 100, after: $cursor) {
          nodes {
            id
            content { __typename ... on Issue { number repository { nameWithOwner } }
                                  ... on DraftIssue { body } }
            fieldValueByName(name: "Impact") {
              ... on ProjectV2ItemFieldSingleSelectValue { name }
            }
          }
          pageInfo { hasNextPage endCursor }
        }
      } }
    }"""
    items = []
    cursor = None
    while True:
        args = ["api", "graphql", "-f", "query=" + query, "-f", "id=" + PROJECT_ID]
        if cursor:
            args += ["-f", "cursor=" + cursor]
        page = json.loads(gh(*args))["data"]["node"]["items"]
        for node in page["nodes"]:
            content = node.get("content") or {}
            content["type"] = content.pop("__typename", "")
            if content.get("repository"):
                content["repository"] = content["repository"]["nameWithOwner"]
            items.append({"id": node["id"], "content": content,
                          "impact": (node.get("fieldValueByName") or {}).get("name")})
        if not page["pageInfo"]["hasNextPage"]:
            return items
        cursor = page["pageInfo"]["endCursor"]
        if not cursor:
            raise RuntimeError("Project pagination returned an empty cursor")


def create_draft(title, body):
    query = """mutation($project: ID!, $title: String!, $body: String!) {
      addProjectV2DraftIssue(input: {projectId: $project, title: $title, body: $body}) {
        projectItem { id }
      }
    }"""
    result = json.loads(gh("api", "graphql", "-f", "query=" + query,
                           "-f", "project=" + PROJECT_ID, "-f", "title=" + title,
                           "-f", "body=" + body))
    return result["data"]["addProjectV2DraftIssue"]["projectItem"]


def edit(item_id, field, value, text=False):
    key = "text" if text else "singleSelectOptionId"
    query = """mutation($project: ID!, $item: ID!, $field: ID!, $value: String!) {
      updateProjectV2ItemFieldValue(input: {projectId: $project, itemId: $item,
        fieldId: $field, value: {KEY: $value}}) { projectV2Item { id } }
    }""".replace("KEY", key)
    gh("api", "graphql", "-f", "query=" + query, "-f", "project=" + PROJECT_ID,
       "-f", "item=" + item_id, "-f", "field=" + field, "-f", "value=" + value)


def parse_commits(messages):
    """Merge all explicitly declared changes for each issue in one push."""
    issues = {}
    for message in messages:
        numbers = set(FIX.findall(message))
        fields = {}
        for key, value in FIELD.findall(message):
            key = key.lower()
            if key in fields:
                raise ValueError(f"Duplicate {key} in one commit")
            fields[key] = value.strip()
        if not numbers:
            continue
        for number in numbers:
            changes = issues.setdefault(number, [])
            if fields:
                changes.append(fields)
    return issues


def merged_changes(changes):
    if not changes:
        return None
    for fields in changes:
        level = fields.get("impact", "").lower()
        if level not in LEVELS:
            raise ValueError("Impact must be High, Medium or Low")
        if level != "low" and not fields.get("changelog"):
            raise ValueError("Changelog is required")
        if level == "high" and not re.fullmatch(r"@[A-Za-z0-9-]+", fields.get("notify", "")):
            raise ValueError("High requires Notify: @login")
    level = max((c["impact"].lower() for c in changes), key=RANK.get)
    texts = list(dict.fromkeys(c.get("changelog", "") for c in changes if c.get("changelog")))
    notify = list(dict.fromkeys(c["notify"] for c in changes if c.get("notify")))
    return {"impact": level, "changelog": " ".join(texts), "notify": " ".join(notify)}


def comments(repo, number):
    pages = json.loads(gh("api", "--paginate", "--slurp",
                          f"repos/{repo}/issues/{number}/comments?per_page=100"))
    return [comment for page in pages for comment in page]


def marker_for(after, number):
    return f"<!-- sailing-changelog:{after}:{number} -->"


def apply_issue(repo, after, number, changes, items):
    issue = json.loads(gh("api", f"repos/{repo}/issues/{number}"))
    if "pull_request" in issue:
        raise RuntimeError(f"#{number} is a pull request")
    matches = [i for i in items if i.get("content", {}).get("number") == int(number)
               and i.get("content", {}).get("repository", "").lower() == repo.lower()]
    if len(matches) != 1:
        raise RuntimeError(f"#{number}: expected exactly one project item")
    item = matches[0]
    merged = merged_changes(changes)
    marker = marker_for(after, number)
    previous = next((c["body"] for c in comments(repo, number) if marker in (c.get("body") or "")), None)
    if previous is None:
        mode = "draft" if merged and item.get("impact") else "issue"
        details = f"Автоматизація пушу: {after[:12]}."
        if merged and merged["impact"] == "high":
            details = f"{merged['notify']} {merged['changelog']}"
        gh("issue", "comment", number, "--repo", repo, "--body",
           f"{details}\n\n{marker}\n<!-- sailing-changelog-mode:{mode} -->")
    else:
        match = re.search(r"<!-- sailing-changelog-mode:(issue|draft) -->", previous)
        if not match:
            raise RuntimeError(f"#{number}: invalid processing marker")
        mode = match.group(1)
    if issue["state"] != "closed":
        gh("issue", "close", number, "--repo", repo, "--reason", "completed")
    edit(item["id"], STATUS, DONE)
    if not merged:
        print(f"Warning: #{number} has no Impact or Changelog metadata", file=sys.stderr)
        return False
    target = item
    if mode == "draft":
        drafts = [i for i in items if i.get("content", {}).get("type") == "DraftIssue"
                  and marker in i.get("content", {}).get("body", "")]
        if len(drafts) > 1:
            raise RuntimeError(f"#{number}: duplicate changelog drafts")
        if drafts:
            target = drafts[0]
        else:
            title = f"#{number}: {merged['changelog'] or 'Додаткова зміна'}"
            target = create_draft(title, marker)
            items.append({"id": target["id"], "content": {"type": "DraftIssue", "body": marker}})
        edit(target["id"], STATUS, DONE)
    edit(target["id"], IMPACT, LEVELS[merged["impact"]])
    if merged["changelog"]:
        edit(target["id"], CHANGELOG, merged["changelog"], text=True)
    print(f"#{number}: Done, {merged['impact']} ({mode})")
    return True


def main():
    event = json.load(open(os.environ["GITHUB_EVENT_PATH"], encoding="utf-8"))
    before, after = event["before"], event["after"]
    if event.get("deleted") or not before.strip("0"):
        raise RuntimeError("Branch deletion or initial push requires manual review")
    repo = os.environ["GITHUB_REPOSITORY"]
    hashes = run("git", "rev-list", "--reverse", after, "--not", before).splitlines()
    messages = [run("git", "show", "-s", "--format=%B", sha) for sha in hashes]
    issues = parse_commits(messages)
    if not issues:
        print("No closing references in this push")
        return
    items = board_items()
    failures = []
    for number, changes in issues.items():
        try:
            if not apply_issue(repo, after, number, changes, items):
                failures.append(number)
        except (RuntimeError, ValueError, json.JSONDecodeError) as error:
            print(f"#{number}: {error}", file=sys.stderr)
            failures.append(number)
    if failures:
        raise RuntimeError("Review issues: " + ", ".join(failures))


if __name__ == "__main__":
    try:
        main()
    except (RuntimeError, ValueError, KeyError, OSError, json.JSONDecodeError) as error:
        print(f"Changelog automation failed: {error}", file=sys.stderr)
        sys.exit(1)
