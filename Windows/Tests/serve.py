from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from sys import argv

handler = partial(SimpleHTTPRequestHandler, directory=Path(__file__).parent)
with ThreadingHTTPServer(("127.0.0.1", 0), handler) as server:
    Path(argv[1]).write_text(str(server.server_port), encoding="ascii")
    server.serve_forever()
