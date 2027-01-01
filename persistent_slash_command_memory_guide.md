# Persistent Slash-Command Memory Guide

## How Green Man implements it

* **Commands:** `/remember <fact>`, `/memories` and `/forget <number or keyword>`. Typed input that starts with `/` is handled locally and never sent to the model, including unknown commands. Typing `/` shows suggestions.
* **Storage:** [`PersistentMemoryStore`](src/GreenMan.Desktop/PersistentMemoryStore.cs) keeps a JSON array of strings in `memories.json`, in the `GreenManV2` local application data directory. Writes are atomic, and a lock file guards access: if another instance holds the lock, the operation reports an error. The file is not encrypted.
* **`/forget`:** an all-digit argument removes that position in the list; anything else removes every entry containing the text, ignoring case.
* **Injection:** memories are added to the system message of each chat and assistant request, including requests to cloud models, as context rather than higher-priority instructions. If the file cannot be read, the request is not sent.

See the [README](README.md#persistent-memories) for use and privacy notes.

The rest of this document explains the general technique. Its Python code is an illustration only, not part of Green Man.

---

Building persistent slash-command memory directly into your own assistant comes down to a simple **four-step loop** that runs in your application code, completely separate from the LLM.

---

## 1. Intercept the Input Before Calling the LLM

When the user submits a message, check the very first character before doing anything else:
* If it starts with **`/`**, parse it as a local command (e.g., `/remember`, `/memories`, `/forget`) and handle it purely in your app's code. **Do not** send the raw command to the LLM.
* If it does **not** start with `/`, treat it as a normal chat message and pass it to the LLM (with saved memories attached).

---

## 2. Read & Write a Local File on Disk

Instead of keeping memories only in RAM (which vanishes when the app or server restarts), back them with a simple file on disk—usually a **JSON file** (`memories.json`) or a **Markdown file** (`MEMORY.md`):
* **On startup:** Load the file into an in-memory list/array. If the file doesn't exist yet, create an empty one (`[]`).
* **On `/remember <fact>`:** Append the new entry (text, maybe an ID and timestamp) to the list and **immediately write the whole file back to disk**.
* **On `/forget <id or keyword>`:** Remove the matching item from the list and rewrite the file to disk.
* **On `/memories`:** Just print the current list directly to the chat UI without calling the LLM at all.

---

## 3. Inject Saved Memories Into Every LLM Request

This is the piece that actually makes the AI "remember." Because LLMs are stateless between API calls (and especially across restarts), your app has to remind the model what it knows on every request:
* Right before sending a normal chat message to `llama-server`, read the saved memories list and format it as a short text block.
* Append that block to the **system prompt** sent with the API call:

```text
You are Green Man, a helpful local AI assistant.

## Persistent Memories
- The user runs Ubuntu on an Alienware 17 R4.
- Preferred backend is Vulkan1 on the RX 9060 XT.
```

Because you rebuild the system prompt from the live memory list on every call, a fact added with `/remember` takes effect on the very next message—and still shows up automatically after a restart.

---

## 4. Minimal Python Example

```python
import json
from pathlib import Path

MEMORY_FILE = Path("memories.json")


def load_memories():
    if not MEMORY_FILE.exists():
        return []
    return json.loads(MEMORY_FILE.read_text(encoding="utf-8"))


def save_memories(memories):
    MEMORY_FILE.write_text(json.dumps(memories, indent=2), encoding="utf-8")


def build_system_prompt(base_prompt, memories):
    if not memories:
        return base_prompt
    bullet_list = "\n".join(f"- {item}" for item in memories)
    return f"{base_prompt}\n\n## Persistent Memories\n{bullet_list}"


def handle_message(user_text, base_prompt):
    memories = load_memories()
    text = user_text.strip()

    if text.startswith("/remember "):
        fact = text[len("/remember "):].strip()
        memories.append(fact)
        save_memories(memories)
        return f"Saved to memory: {fact}"

    if text == "/memories":
        if not memories:
            return "No memories saved yet."
        return "\n".join(f"{i+1}. {m}" for i, m in enumerate(memories))

    if text.startswith("/forget "):
        query = text[len("/forget "):].strip().lower()
        remaining = [m for m in memories if query not in m.lower()]
        save_memories(remaining)
        return f"Removed {len(memories) - len(remaining)} matching memory entry(s)."

    # Normal chat turn: inject memories into the system prompt
    system_prompt = build_system_prompt(base_prompt, memories)
    return call_llm(system_prompt=system_prompt, user_message=text)
```

---

## Summary & Scaling Notes

* **Your code owns the memory, not the LLM.** The slash commands are UI triggers that update a file on disk, and system-prompt injection is what feeds that file back to the model every time it thinks.
* **Scaling up later:** As `memories.json` grows large over time, you can upgrade Step 3 from injecting everything to either keeping the file compact/summarized or searching for only the relevant entries before injecting them.