"""TCP proxy 127.0.0.1:LISTEN -> 127.0.0.1:UPSTREAM. The first request containing 'POST /api/rooms/.../messages'
is forwarded, but its response is swallowed and the client connection reset: the message is stored, the reply is lost.
Usage: python dropproxy.py LISTEN UPSTREAM [nodrop]"""
import socket, sys, threading, struct

LISTEN, UP = int(sys.argv[1]), int(sys.argv[2])
armed = [len(sys.argv) < 4 or sys.argv[3] == 'lostreq']
LOSTREQ = len(sys.argv) > 3 and sys.argv[3] == 'lostreq'

def pipe_up(c, u, state):
    try:
        while True:
            d = c.recv(65536)
            if not d:
                break
            if armed[0] and b'POST /api/rooms/' in d and b'/messages' in d:
                armed[0] = False
                state['drop'] = True
                if LOSTREQ:
                    print('request not forwarded', flush=True)
                    c.setsockopt(socket.SOL_SOCKET, socket.SO_LINGER, struct.pack('ii', 1, 0))
                    c.close(); u.close()
                    return
                print('dropping the reply to', d.split(b'\r\n', 1)[0].decode(), flush=True)
            u.sendall(d)
    except OSError:
        pass

def pipe_down(c, u, state):
    try:
        while True:
            d = u.recv(65536)
            if not d:
                break
            if state.get('drop'):
                c.setsockopt(socket.SOL_SOCKET, socket.SO_LINGER, struct.pack('ii', 1, 0))
                c.close(); u.close()
                return
            c.sendall(d)
    except OSError:
        pass
    for s in (c, u):
        try: s.close()
        except OSError: pass

srv = socket.socket(); srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
srv.bind(('127.0.0.1', LISTEN)); srv.listen(50)
print('proxy up', flush=True)
while True:
    c, _ = srv.accept()
    u = socket.create_connection(('127.0.0.1', UP))
    st = {}
    threading.Thread(target=pipe_up, args=(c, u, st), daemon=True).start()
    threading.Thread(target=pipe_down, args=(c, u, st), daemon=True).start()
