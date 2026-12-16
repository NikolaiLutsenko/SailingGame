"""Work with the chat and item controls of one visual run using its .result.json path."""

import argparse
import json
from pathlib import Path
import sys


RESULT_SUFFIX = ".result.json"


def read_chat(path, run_id, count):
    answers = {}
    received = set()
    if not run_id:
        return answers, received
    try:
        contents = path.read_bytes()
    except FileNotFoundError:
        return answers, received
    for line in contents.split(b"\n")[:-1]:
        if not line.strip():
            continue
        try:
            reply = json.loads(line)
        except (json.JSONDecodeError, UnicodeDecodeError):
            continue
        if not isinstance(reply, dict) or reply.get("runId") != run_id:
            continue
        number, text = reply.get("n"), reply.get("text")
        if type(number) is not int or not 1 <= number <= count:
            continue
        if reply.get("received") is True:
            received.add(number)
        if isinstance(text, str) and text.strip():
            answers[number] = text
            received.add(number)
    return answers, received


def append_events(path, events):
    with path.open("a", encoding="utf-8", newline="\n") as stream:
        # Start on a fresh line even if the previous writer stopped mid-record.
        stream.write("\n" + "".join(json.dumps(event, ensure_ascii=False) + "\n" for event in events))


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("result", type=Path, help="the marks path printed by lock.ps1 launch")
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("questions", help="list messages still waiting for a reply")
    commands.add_parser("receive", help="accept pending messages into the active agent session")
    commands.add_parser("summary", help="show the checklist and conversation together as JSON")
    commands.add_parser("controls", help="list available controls and their current checklist attachments")
    attach = commands.add_parser("attach", help="attach an available control to a checklist item")
    attach.add_argument("item", type=int, help="1-based checklist item number")
    attach.add_argument("control", help="control ID printed by controls")
    reply = commands.add_parser("answer", help="reply to an ID printed by questions")
    reply.add_argument("id")
    reply.add_argument("text")
    args = parser.parse_args()

    if not args.result.name.endswith(RESULT_SUFFIX):
        parser.error(f"expected a {RESULT_SUFFIX} file")
    run_file = args.result.name.removesuffix(RESULT_SUFFIX)
    answers_path = args.result.with_name(run_file + ".answers.jsonl")
    try:
        result = json.loads(args.result.read_text(encoding="utf-8-sig"))
        if args.command in ("controls", "attach"):
            items = result["items"]
            available = result.get("availableControls")
            if available is None or not result.get("runId"):
                parser.error("this build does not support checklist controls")
            attached = {
                control["id"]: number
                for number, item in enumerate(items, 1)
                for control in item.get("controls", [])
            }
            if args.command == "controls":
                print(json.dumps(
                    {
                        "items": [{"item": number, "text": item["text"]} for number, item in enumerate(items, 1)],
                        "controls": [{**control, "item": attached.get(control["id"])} for control in available],
                    },
                    ensure_ascii=False,
                    indent=2,
                ))
                return
            if not 1 <= args.item <= len(items):
                parser.error(f"no checklist item {args.item}")
            if not any(control["id"] == args.control for control in available):
                parser.error(f"unknown checklist control {args.control}")
            existing = attached.get(args.control)
            if existing is not None:
                if existing != args.item:
                    parser.error(f"{args.control} is already attached to item {existing}")
                return
            append_events(args.result.with_name(run_file + ".controls.jsonl"), [
                {"runId": result["runId"], "item": args.item, "id": args.control},
            ])
            return
        messages = result["messages"]
        run_id = result.get("runId")
        if args.command == "answer":
            if not run_id:
                parser.error("this run was recorded by a build without chat replies")
            run, _, number = args.id.partition("/")
            if run != run_id or not number.isascii() or not number.isdecimal() or not 1 <= int(number) <= len(messages):
                parser.error(f"no message {args.id} in this run")
            if not args.text.strip():
                parser.error("reply is empty")
            entry = {"runId": run_id, "n": int(number), "text": args.text.strip()}
            append_events(answers_path, [entry])
            return

        answers, received = read_chat(answers_path, run_id, len(messages))
        if args.command in ("questions", "receive"):
            if not run_id:
                parser.error("this run was recorded by a build without chat replies")
            pending = [(n, text) for n, text in enumerate(messages, 1) if n not in answers]
            if args.command == "receive":
                events = [{"runId": run_id, "n": n, "received": True} for n, _ in pending if n not in received]
                if events:
                    append_events(answers_path, events)
            for n, text in pending:
                print(f"{run_id}/{n} {text}")
        else:
            result["chat"] = [
                {"id": f"{run_id}/{n}" if run_id else None, "text": text, "received": n in received, "answer": answers.get(n)}
                for n, text in enumerate(messages, 1)
            ]
            print(json.dumps(result, ensure_ascii=False, indent=2))
    except (OSError, ValueError, KeyError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
