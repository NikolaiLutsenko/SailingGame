import importlib.util
import json
import unittest
from unittest.mock import patch
from pathlib import Path

spec = importlib.util.spec_from_file_location("push", Path(__file__).with_name("push.py"))
push = importlib.util.module_from_spec(spec)
spec.loader.exec_module(push)


class PushTests(unittest.TestCase):
    def test_batch_groups_changes_by_issue(self):
        changes = push.parse_commits([
            "One\n\nFixes #12\nImpact: Medium\nChangelog: Перша зміна.",
            "Two\n\nFixes #12\nImpact: High\nChangelog: Друга зміна.\nNotify: @colleague",
            "Three\n\nFixes #13\nImpact: Low",
        ])
        self.assertEqual(set(changes), {"12", "13"})
        self.assertEqual(push.merged_changes(changes["12"]), {
            "impact": "high", "changelog": "Перша зміна. Друга зміна.",
            "notify": "@colleague"})
        self.assertEqual(push.merged_changes(changes["13"])["impact"], "low")

    def test_ignores_mentions_and_rejects_invalid_high(self):
        self.assertEqual(push.parse_commits(["See #12", "Fixes #13"]), {"13": []})
        with self.assertRaises(ValueError):
            push.merged_changes(push.parse_commits(["Fixes #12\nImpact: High\nChangelog: Зміна"])["12"])

    def test_replay_reuses_original_and_does_not_repeat_notification(self):
        marker = push.marker_for("abc", "12")
        existing = f"@colleague Зміна\n{marker}\n<!-- sailing-changelog-mode:issue -->"
        item = {"id": "card", "impact": "🔴 High", "content": {
            "number": 12, "repository": "owner/repo"}}
        calls = []

        def fake_gh(*args):
            calls.append(args)
            if args[:2] == ("api", "repos/owner/repo/issues/12"):
                return json.dumps({"state": "closed"})
            if args[:3] == ("api", "--paginate", "--slurp"):
                return json.dumps([[{"body": existing}]])
            return ""

        change = [{"impact": "High", "changelog": "Зміна", "notify": "@colleague"}]
        with patch.object(push, "gh", side_effect=fake_gh):
            self.assertTrue(push.apply_issue("owner/repo", "abc", "12", change, [item]))
        self.assertFalse(any(call[:2] == ("issue", "comment") for call in calls))
        self.assertFalse(any(call[:2] == ("project", "item-create") for call in calls))

    def test_existing_record_uses_existing_draft_on_retry(self):
        marker = push.marker_for("abc", "12")
        existing = f"{marker}\n<!-- sailing-changelog-mode:draft -->"
        item = {"id": "card", "impact": "🟡 Medium", "content": {
            "number": 12, "repository": "owner/repo"}}
        draft = {"id": "draft", "content": {"type": "DraftIssue", "body": marker}}
        calls = []

        def fake_gh(*args):
            calls.append(args)
            if args[:2] == ("api", "repos/owner/repo/issues/12"):
                return json.dumps({"state": "closed"})
            if args[:3] == ("api", "--paginate", "--slurp"):
                return json.dumps([[{"body": existing}]])
            return ""

        with patch.object(push, "gh", side_effect=fake_gh):
            push.apply_issue("owner/repo", "abc", "12", [{
                "impact": "Medium", "changelog": "Зміна"}], [item, draft])
        self.assertFalse(any(call[:2] == ("project", "item-create") for call in calls))
        self.assertTrue(any("item=draft" in call for call in calls))


if __name__ == "__main__":
    unittest.main()
