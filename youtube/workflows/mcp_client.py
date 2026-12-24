"""A minimal MCP client over stdio, for driving the Foundry apps' servers from scripts.

    from mcp_client import Server
    with Server(EXE) as sfx:
        print(sfx.call("list_templates"))
"""
import json
import subprocess
import sys


class ToolError(Exception):
    pass


class Server:
    def __init__(self, exe, cwd=None, env=None, args=("--mcp",)):
        self.process = subprocess.Popen([exe, *args], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                        cwd=cwd, env=env, text=True, encoding="utf-8")
        self.next_id = 0
        self.request("initialize", {"protocolVersion": "2025-06-18", "capabilities": {},
                                    "clientInfo": {"name": "youtube-scripts", "version": "1"}})
        self.send({"jsonrpc": "2.0", "method": "notifications/initialized"})

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.close()

    def send(self, message):
        self.process.stdin.write(json.dumps(message) + "\n")
        self.process.stdin.flush()

    def request(self, method, params):
        self.next_id += 1
        self.send({"jsonrpc": "2.0", "id": self.next_id, "method": method, "params": params})
        while True:
            line = self.process.stdout.readline()
            if not line:
                sys.exit("The server stopped.")
            reply = json.loads(line)
            if reply.get("id") == self.next_id:
                if "error" in reply:
                    raise ToolError(f"{method}: {reply['error']}")
                return reply["result"]

    def tools(self):
        return self.request("tools/list", {})["tools"]

    def call(self, tool, **arguments):
        """Calls a tool and returns its text; raises ToolError if the tool reports an error."""
        result = self.request("tools/call", {"name": tool, "arguments": arguments})
        text = "".join(part.get("text", "") for part in result.get("content", []))
        if result.get("isError"):
            raise ToolError(f"{tool}: {text}")
        return text

    def close(self):
        self.process.stdin.close()
        self.process.wait(timeout=60)
