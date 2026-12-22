"""Work with the chat and item controls of one visual run using its .result.json path."""

import argparse
import ctypes
import json
import os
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


def shot_of(result, result_path, number):
    """The message's picture: its absolute path, the camera and the part of the frame it shows."""
    for shot in result.get("shots", []):
        if shot["n"] == number:
            return {"path": str(result_path.with_name(shot["file"]).resolve()), **{k: v for k, v in shot.items() if k not in ("n", "file")}}
    return None


def append_events(path, events):
    with path.open("a", encoding="utf-8", newline="\n") as stream:
        # Start on a fresh line even if the previous writer stopped mid-record.
        stream.write("\n" + "".join(json.dumps(event, ensure_ascii=False) + "\n" for event in events))


def pending_messages(result, answers_path, start=0, *, acknowledge=False):
    messages = result["messages"]
    run_id = result["runId"]
    answers, received = read_chat(answers_path, run_id, len(messages))
    pending = [(n, messages[n - 1]) for n in range(start + 1, len(messages) + 1) if n not in answers]
    if acknowledge:
        events = [{"runId": run_id, "n": n, "received": True} for n, _ in pending if n not in received]
        if events:
            append_events(answers_path, events)
    return pending


def watch(result_path, answers_path, pid):
    # Hold the exact process handle, even if Windows later reuses its PID.
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenProcess.argtypes = (ctypes.c_ulong, ctypes.c_int, ctypes.c_ulong)
    kernel.OpenProcess.restype = ctypes.c_void_p
    kernel.WaitForSingleObject.argtypes = (ctypes.c_void_p, ctypes.c_ulong)
    kernel.WaitForSingleObject.restype = ctypes.c_ulong
    kernel.CloseHandle.argtypes = (ctypes.c_void_p,)
    handle = kernel.OpenProcess(0x00100000, False, pid)  # SYNCHRONIZE
    if not handle and ctypes.get_last_error() != 87:  # ERROR_INVALID_PARAMETER: PID is gone
        raise ctypes.WinError(ctypes.get_last_error())

    def emit(event, **data):
        print(json.dumps({"event": event, **data}, ensure_ascii=False), flush=True)

    seen = 0
    states = []
    run_id = None
    result_available = False
    try:
        closed = not handle
        emit("watching", pid=pid)
        while True:
            try:
                result = json.loads(result_path.read_text(encoding="utf-8-sig"))
            except (FileNotFoundError, PermissionError, json.JSONDecodeError, UnicodeDecodeError):
                # The result may not exist yet or may be in the middle of replacement.
                result_available = False
            else:
                result_available = True
                if not result.get("runId"):
                    raise ValueError("this run was recorded by a build without chat replies")
                if run_id is None:
                    run_id = result["runId"]
                elif run_id != result["runId"]:
                    raise ValueError("the result file now belongs to a different run")
                count = len(result["messages"])
                if count > seen:
                    try:
                        pending = pending_messages(result, answers_path, seen, acknowledge=True)
                    except PermissionError:
                        if closed:
                            raise
                    else:
                        for n, text in pending:
                            shot = shot_of(result, result_path, n)
                            emit("message", id=f"{run_id}/{n}", text=text, **({"shot": shot} if shot else {}))
                        seen = count
                updated = [item["state"] for item in result["items"]]
                for n, state in enumerate(updated, 1):
                    previous = states[n - 1] if n <= len(states) else "unseen"
                    if state != previous:
                        emit("mark", item=n, state=state)
                states = updated

            if closed:
                emit("closed", marks=states, messages=seen, result_available=result_available)
                return
            status = kernel.WaitForSingleObject(handle, 400)
            if status == 0xFFFFFFFF:  # WAIT_FAILED
                raise ctypes.WinError(ctypes.get_last_error())
            closed = status == 0  # WAIT_OBJECT_0
    finally:
        if handle:
            kernel.CloseHandle(handle)


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("result", type=Path, help="the marks path printed by lock.ps1 launch")
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("questions", help="list messages still waiting for a reply")
    commands.add_parser("receive", help="accept pending messages into the active agent session")
    monitor = commands.add_parser("watch", help="stream new messages, marks and process exit as JSON lines")
    monitor.add_argument("pid", type=int, help="the game PID printed by lock.ps1 launch")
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
        if args.command == "watch":
            if os.name != "nt":
                parser.error("watch requires Windows")
            if not 0 < args.pid <= 0xFFFFFFFF:
                parser.error("expected a positive Windows process ID")
            try:
                watch(args.result, answers_path, args.pid)
            except KeyboardInterrupt:
                pass
            return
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

        if args.command in ("questions", "receive"):
            if not run_id:
                parser.error("this run was recorded by a build without chat replies")
            pending = pending_messages(result, answers_path, acknowledge=args.command == "receive")
            for n, text in pending:
                shot = shot_of(result, args.result, n)
                print(f"{run_id}/{n} {text}" + (f" [shot {json.dumps(shot, ensure_ascii=False)}]" if shot else ""))
        else:
            answers, received = read_chat(answers_path, run_id, len(messages))
            result["chat"] = [
                {"id": f"{run_id}/{n}" if run_id else None, "text": text, "received": n in received, "answer": answers.get(n),
                 "shot": shot_of(result, args.result, n)}
                for n, text in enumerate(messages, 1)
            ]
            print(json.dumps(result, ensure_ascii=False, indent=2))
    except (OSError, ValueError, KeyError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
