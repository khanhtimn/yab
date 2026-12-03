from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from sys import argv

directory = Path(argv[2]) if len(argv) == 3 else Path(__file__).parent
handler = partial(SimpleHTTPRequestHandler, directory=directory)
with ThreadingHTTPServer(("127.0.0.1", 0), handler) as server:
    Path(argv[1]).write_text(str(server.server_port), encoding="ascii")
    server.serve_forever()
