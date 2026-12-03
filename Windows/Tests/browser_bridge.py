"""Exercise the Windows DLL through its public C ABI without opening a page."""

import ctypes
import json
import os
from pathlib import Path
import sys
import uuid
from contextlib import closing


def bind(dll, name, result, *args):
    function = getattr(dll, "yab_browser_" + name)
    function.restype = result
    function.argtypes = args
    return function


class Browser:
    def __init__(self, dll, window_id=None, **configuration):
        pointer, string, length = ctypes.c_void_p, ctypes.c_char_p, ctypes.c_int32
        version = bind(dll, "abi_version", ctypes.c_uint32)
        assert version() == 1
        create = bind(dll, "create_v1", pointer, string, length)
        self.destroy = bind(dll, "destroy_v1", None, pointer)
        self.apply = bind(dll, "apply_v1", length, pointer, string, length)
        self.read = bind(dll, "read_v1", length, pointer, pointer, length)
        self.read_session = bind(dll, "session_read_v1", length, pointer, pointer, length)
        self.window_id = window_id or str(uuid.uuid4())
        data = json.dumps(dict(windowID=self.window_id, **configuration)).encode("utf-8")
        self.handle = create(data, len(data))
        assert self.handle

    def close(self):
        self.destroy(self.handle)

    def command(self, operation, window_id=None, **arguments):
        request = dict(operation=operation, **arguments)
        if window_id:
            request = dict(windowID=window_id, command=request)
        data = json.dumps(request).encode("utf-8")
        assert self.apply(self.handle, data, len(data)) == 0, operation
        return self.reply()

    def reply(self):
        return self.read_json(self.read)

    def session(self):
        return self.read_json(self.read_session)

    def read_json(self, read):
        size = read(self.handle, None, 0)
        assert size > 0
        output = ctypes.create_string_buffer(size)
        assert read(self.handle, output, size) == size
        return json.loads(output.raw)


def exercise(dll):
    route = "https://search.example/?q=%s"
    page = "http://127.0.0.1:8765/refresh"
    capabilities = dict(canReload=True, canFullScreen=True, isFullScreen=False)
    with closing(Browser(dll, searchTemplate=route)) as browser:
        surface = browser.reply()["selection"]["surface"]
        assert browser.command("submit", text=page.removeprefix("http://"))["navigateTo"] == page
        browser.command("observe", observation=dict(kind="started", surface=surface, navigationID=1))
        assert browser.command("observe", observation=dict(kind="completed", surface=surface, navigationID=1,
                                                            url=page, title="Refresh Guide"))["accepted"]

        args = dict(text="refresh", surface=surface, capabilities=capabilities)
        reply = browser.command("offers", **args)
        assert reply["accepted"] and "navigateTo" not in reply and "commandEffect" not in reply
        field = reply["field"]
        command, history, search = field["offers"]
        assert [command["kind"], history["kind"], search["kind"]] == ["command", "history", "search"]
        assert command["command"] == dict(id="reload", aliases=["refresh"], shortcut="Ctrl+R", exactMatch=True)
        assert history["url"] == page and search["url"] == "https://search.example/?q=refresh"
        activation = dict(offerContext=field["context"], **args)
        result = browser.command("activateOffer", offer=command, **activation)
        assert result["accepted"] and result["commandEffect"] == dict(id="reload", surface=surface)
        assert browser.command("activateOffer", offer=history, **activation)["navigateTo"] == page
        assert browser.command("activateOffer", offer=search, **activation)["navigateTo"] == search["url"]
        assert not browser.command("activateOffer", offer=dict(search, url="https://other.example/"), **activation)["accepted"]

        paths = {r"C:\Fixture Folder\a #4.html": "file:///C:/Fixture%20Folder/a%20%234.html",
                 r"\\fixture-host\share\a b.html": "file://fixture-host/share/a%20b.html"}
        for text, expected in paths.items():
            file_field = browser.command("offers", **dict(args, text=text))["field"]
            file, = file_field["offers"]
            assert file["kind"] == "file" and file["url"] == expected
            assert browser.command("activateOffer", offer=file, **dict(activation, text=text,
                                                                      offerContext=file_field["context"]))["navigateTo"] == expected
        assert "navigateTo" not in browser.command("submit", text=r"\\fixture-host")

        replacement = browser.command("replaceSurface")["selection"]["surface"]
        assert not browser.command("activateOffer", offer=command, **dict(activation, surface=replacement))["accepted"]

    with closing(Browser(dll)) as browser:
        assert browser.command("submit", text="loose words")["navigateTo"] == "https://www.google.com/search?q=loose%20words"
    with closing(Browser(dll, searchTemplate="https://%s.example/")) as browser:
        assert "navigateTo" not in browser.command("submit", text="loose words")


def exercise_moves(dll):
    with closing(Browser(dll)) as browser:
        source = browser.command("createSpace", name="Work", ownSignIns=True)["selection"]["spaceID"]
        address = "http://127.0.0.1:8765/profile.html"
        first = browser.command("submit", text=address)["selection"]["surface"]
        second = browser.command("newTab", text=address + "?second")["selection"]["surface"]
        browser.command("splitTabs", firstTabID=first["tabID"], secondTabID=second["tabID"])
        target = browser.command("createSpace", name="Shared", ownSignIns=False)["selection"]["spaceID"]
        browser.command("selectSpace", spaceID=source)
        browser.command("observe", observation=dict(kind="started", surface=first, navigationID=1))
        moved = browser.command("moveTab", tabID=first["tabID"], spaceID=target)
        assert moved["accepted"] and moved["navigations"] == []
        assert moved["snapshot"]["visibleSurfaces"] == []
        addressed = browser.command("observe", observation=dict(kind="completed", surface=first, navigationID=1,
                                                                url=address, title="Completed while parked"))
        assert addressed["accepted"]
        selected = browser.command("selectSpace", spaceID=target)
        assert selected["snapshot"]["visibleSurfaces"] == [first, second]
        assert selected["selection"]["profileID"] == source
        undone = browser.command("undoMove")
        assert undone["selection"]["spaceID"] == source
        assert undone["snapshot"]["visibleSurfaces"] == [first, second]
        browser.command("selectSpace", spaceID=target)
        browser.command("removeSpace", spaceID=source)
        assert browser.reply()["selection"]["profileID"] == source
        assert not browser.command("observe", observation=dict(kind="started", surface=first, navigationID=2))["accepted"]


def exercise_session(dll):
    page = "https://example.test/kept"
    second = str(uuid.uuid4())
    with closing(Browser(dll)) as first:
        surface = first.command("submit", text=page)["selection"]["surface"]
        first.command("observe", observation=dict(kind="started", surface=surface, navigationID=1, url=page))
        first.command("observe", observation=dict(kind="completed", surface=surface, navigationID=1, url=page))
        first.command("setTabPlacement", tabID=surface["tabID"], placement="kept")
        mirror, = first.command("openWindow", window_id=second)["snapshot"]["rows"][0]["tabs"]
        assert mirror["mirrorID"] == surface["tabID"]
        assert mirror["surface"]["tabID"] != surface["tabID"]
        first.command("newTab")
        saved = first.session()
        assert saved["version"] == 1 and saved["revision"] > 0 and len(saved["windows"]) == 2
        window_id = first.window_id
    with closing(Browser(dll, window_id=window_id, session=saved)) as restored:
        assert restored.reply()["snapshot"]["visibleSurfaces"] == []
        tab, = restored.reply()["snapshot"]["rows"][0]["tabs"]
        assert tab["surface"]["tabID"] == surface["tabID"]
        assert tab["surface"]["generation"] != surface["generation"] and tab["url"] == page
        secondary, = restored.command("current", window_id=second)["snapshot"]["rows"][0]["tabs"]
        assert secondary["surface"]["tabID"] == mirror["surface"]["tabID"]


def exercise_private_sessions(dll):
    with closing(Browser(dll)) as browser:
        regular = browser.command("submit", text="http://127.0.0.1/regular")["selection"]["surface"]
        root = browser.command("newTab", privacy="private")["selection"]
        session_id = root["privateSessionID"]
        address = "http://127.0.0.1/private-only-marker"
        child = browser.command("openFrom", surface=root["surface"], text=address)
        assert child["selection"]["privateSessionID"] == session_id and child["navigateTo"] == address
        surface = child["selection"]["surface"]
        event = dict(surface=surface, navigationID=1, url=address, title="Private-only marker")
        browser.command("observe", observation=dict(kind="started", **event))
        browser.command("observe", observation=dict(kind="completed", **event))
        browser.command("splitTabs", firstTabID=regular["tabID"], secondTabID=surface["tabID"])
        row = browser.session()["windows"][0]["rows"][0]
        assert [tab["id"] for tab in row["tabs"]] == [regular["tabID"]]
        assert row["splits"] == [] and "selectedTabID" not in row
        browser.command("closeTab", tabID=root["surface"]["tabID"])
        browser.command("closeTab", tabID=surface["tabID"])
        assert not browser.command("observe", observation=dict(kind="openLink", **event))["accepted"]
        assert not browser.command("openFrom", surface=surface, text=address)["accepted"]
        field = browser.command("offers", text="private-only marker", surface=regular)["field"]
        assert all(offer["kind"] != "history" for offer in field["offers"])
        fresh = browser.command("newTab", privacy="private")["selection"]
        assert fresh["privateSessionID"] != session_id

    with closing(Browser(dll, privateOnly=True)) as browser:
        blank = browser.reply()["selection"]
        assert blank["privateSessionID"]
        browser.command("closeTab", tabID=blank["surface"]["tabID"])
        submitted = browser.command("submit", text="http://127.0.0.1/private-window")
        assert submitted["selection"]["privateSessionID"] != blank["privateSessionID"]
        assert browser.read_session(browser.handle, None, 0) == -1


if __name__ == "__main__":
    bridge, runtime = map(Path, sys.argv[1:])
    with os.add_dll_directory(str(runtime.resolve())):
        dll = ctypes.CDLL(str(bridge.resolve()))
        exercise(dll)
        exercise_moves(dll)
        exercise_session(dll)
        exercise_private_sessions(dll)
    print("Windows browser ABI v1 offers, moves, session restore, and private sessions passed.")
