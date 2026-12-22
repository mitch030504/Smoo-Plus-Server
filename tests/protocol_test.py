#!/usr/bin/env python3
"""Talks to a real server like the game does and checks the bytes that come back.

    dotnet build Server -c Release -o /tmp/server && python3 tests/protocol_test.py /tmp/server/Server.dll
    python3 tests/protocol_test.py --classic <another server's Server.dll>    # only what every server must do
"""
import json, os, socket, struct, subprocess, sys, tempfile, time

INIT, PLAYER, CAP, GAME, TAG, CONNECT, DISCONNECT, COSTUME, SHINE, CAPTURE, STAGE = range(1, 12)
COIN, CHECKPOINT, MOONROCK = 13, 14, 15
OLD, RECOMP_100, RECOMP_141 = 0xFFFF, 0x5E10, 0x5E11


class Client:
    def __init__(self, number, hello=OLD, name=b'', again=0):
        self.id = bytes([number] * 16)
        self.socket = socket.create_connection(('127.0.0.1', PORT), 5)
        self.socket.settimeout(5)
        self.data = b''
        self.send(CONNECT, struct.pack('<IH32s', again, hello, name or b'P%d' % number))
        self.init = self.wait(INIT)[1]

    def send(self, kind, body=b'', size=None):
        self.socket.sendall(self.id + struct.pack('<hh', kind, len(body) if size is None else size) + body)

    def packet(self):
        while len(self.data) < 20 or len(self.data) < 20 + struct.unpack_from('<h', self.data, 18)[0]:
            new = self.socket.recv(65536)
            if not new:
                raise EOFError
            self.data += new
        kind, size = struct.unpack_from('<hh', self.data, 16)
        found = self.data[:16], self.data[20:20 + size]
        self.data = self.data[20 + size:]
        return kind, *found

    def wait(self, kind, sender=None):
        while True:
            got, who, body = self.packet()
            if got == kind and (sender is None or who == sender.id):
                return who, body

    def next_costume_or_capture(self, sender):
        """(so that a costume that doesn't come is noticed at once: a capture is sent right after it)"""
        while True:
            kind, who, body = self.packet()
            if who == sender.id and kind in (COSTUME, CAPTURE) and any(body):
                return kind, body

    def closed(self):
        try:
            while True:
                self.packet()
        except (EOFError, ConnectionError):
            return True
        except TimeoutError:
            return False


def text(value, size):
    return value.encode().ljust(size, b'\0')


def game(stage='CapWorldHomeStage'):
    return b'\0\2' + text(stage, 0x40)  # (scenario 1 there is a new save: some servers wait with moons then)


def costume(body, cap):
    return text(body, 32) + text(cap, 32)


def classic():
    a, b = Client(1), Client(2)
    assert a.init == b.init == struct.pack('<H', 4), (a.init, b.init)
    assert a.wait(CONNECT, b)[1][6:38] == text('P2', 32) and b.wait(CONNECT, a)[1][6:38] == text('P1', 32)
    a.send(GAME, game()), b.send(GAME, game())
    assert b.wait(GAME, a)[1] == game()
    # each kind arrives as it was sent, also with what newer clients add at the end
    for kind, body in ((PLAYER, bytes(range(0x38))), (CAP, bytes(range(1, 0x51))), (CAP, bytes(range(1, 0x61))),
                       (TAG, b'\x13\1\x05\x02\0'), (TAG, b'\3\1\x05\x02\0\0'), (COSTUME, costume('MarioKing', 'Mario')),
                       (CAPTURE, text('Kuribo', 32))):
        a.send(kind, body)
        while (got := b.wait(kind, a)[1]) != body:
            assert not any(got), (kind, got)  # (the server's own empty ones for a new player)
    # a moon reaches the others, and whoever comes later
    a.send(SHINE, struct.pack('<i', 1134))
    assert b.wait(SHINE)[1][:4] == struct.pack('<i', 1134)
    c = Client(3)
    c.send(GAME, game()), c.send(COSTUME, costume('Mario', 'Mario'))
    assert c.wait(SHINE)[1][:4] == struct.pack('<i', 1134)
    assert b.wait(CONNECT, c)
    c.socket.close()
    assert b.wait(DISCONNECT, c)
    # full
    c = Client(3)
    b.wait(CONNECT, c)
    d = Client(4)
    b.wait(CONNECT, d)
    assert c.init == d.init == struct.pack('<H', 4) and Client(5).init == struct.pack('<H', 1)
    return a, b, c, d


def recomp(a, b, c, d):
    refused = Client(6, RECOMP_100)
    assert refused.init[:2] == struct.pack('<H', 1), refused.init
    c.socket.close()
    b.wait(DISCONNECT, c)
    d.socket.close()
    b.wait(DISCONNECT, d)
    c = Client(3, RECOMP_100)
    b.wait(CONNECT, c)  # (joined: from here on they get what the others send)
    d = Client(4, RECOMP_141)
    b.wait(CONNECT, d)
    assert c.init == d.init == struct.pack('<HHI', 4, 0x5E10, 1), (c.init, d.init)
    for player in (c, d):
        player.send(GAME, game())

    # a 1.4.1 outfit: only a player with game 1.4.1 gets it
    d.send(COSTUME, costume('MarioZombie', 'MarioKing')), d.send(CAPTURE, text('end', 32))
    for player in (a, b, c):
        assert player.next_costume_or_capture(d) == (COSTUME, costume('Mario', 'MarioKing'))
        assert player.next_costume_or_capture(d) == (CAPTURE, text('end', 32))
    # also when joining later or coming back with the other game version
    for hello, body in ((RECOMP_141, 'MarioZombie'), (RECOMP_100, 'Mario')):
        c.socket.close()
        b.wait(DISCONNECT, c)
        c = Client(3, hello, again=1)
        assert c.wait(COSTUME, d)[1] == costume(body, 'MarioKing')
    c.send(GAME, game())

    # too short, or not in the game: dropped, and nobody is disconnected
    b.wait(GAME, c)
    for kind, body in ((COSTUME, b'x' * 63), (PLAYER, b''), (SHINE, b'\1'), (MOONROCK, struct.pack('<i', 99)),
                       (COIN, text('obj1', 64) + struct.pack('<i', -1) + text('x', 64)), (CHECKPOINT, text('nope', 64))):
        c.send(kind, body)
    c.send(CHECKPOINT, text('obj1143', 64))
    kinds = []
    while (got := b.packet())[0] != CHECKPOINT:
        kinds += [got[0]] if got[1] == c.id else []
    assert got[2] == text('obj1143', 64) and not set(kinds) & {COSTUME, PLAYER, SHINE, COIN, MOONROCK}, kinds
    # a size that can't be: only that player is disconnected
    c.send(PLAYER, size=-5)
    assert c.closed() and b.wait(DISCONNECT, c)
    c = Client(3)
    c.send(PLAYER, size=257)  # (one more than older clients take: they would all disconnect)
    assert c.closed()
    # a player who restarts the game may not have saved the moons and coins they were sent: they come again
    coin = text('obj7', 64) + struct.pack('<i', 0) + text('CapWorldHomeStage', 64)
    a.send(SHINE, struct.pack('<i', 77) + b'\0')
    a.send(COIN, coin)
    a.send(CHECKPOINT, text('obj1143', 64))
    c = Client(3, RECOMP_100)
    for _ in range(2):
        c.send(COSTUME, costume('Mario', 'Mario'))
        missing = {(SHINE, struct.pack('<i', 77)), (COIN, coin[:64]), (CHECKPOINT, text('obj1143', 64))}
        while missing:
            kind, _, body = c.packet()
            missing = {(k, start) for k, start in missing if k != kind or not body.startswith(start)}
        c.socket.close()
        b.wait(DISCONNECT, c)
        c = Client(3, RECOMP_100)
    # a player whose connection broke comes back before the server notices: the full server isn't full for them
    again = Client(3, RECOMP_100, again=1)
    assert again.init[:2] == struct.pack('<H', 4), again.init
    again.socket.close()
    # a name goes into the game's texts, where 0x0E starts a command and crashes everyone else's game
    b.send(CONNECT, struct.pack('<IH32s', 0, OLD, b'P2\x0e\x0f\xc0\x8e\x1b'))
    name = a.wait(CONNECT, b)[1][6:]
    assert name.startswith(b'P2??') and min(name.rstrip(b'\0')) >= 0x20, name
    # a name that isn't text must not keep the next player out
    c = Client(3, name=b'\xff' * 32)
    b.wait(CONNECT, c)
    d.socket.close()
    b.wait(DISCONNECT, d)
    assert Client(4).wait(CONNECT, c)[1][6:]
    a.send(TAG, b'\x13\1\x05\x02\0')
    assert b.wait(TAG, a)


if __name__ == '__main__':
    is_classic = '--classic' in sys.argv
    server = os.path.abspath([x for x in sys.argv[1:] if x != '--classic'][0])
    with socket.socket() as probe:
        probe.bind(('127.0.0.1', 0))
        PORT = probe.getsockname()[1]
    with tempfile.TemporaryDirectory() as folder:
        with open(folder + '/settings.json', 'w') as out:
            json.dump({'Server': {'Address': '127.0.0.1', 'Port': PORT, 'MaxPlayers': 4}}, out)
        with open(folder + '/log', 'w') as log:
            run = subprocess.Popen(['dotnet', server] if server.endswith('.dll') else [server], cwd=folder, stdin=subprocess.DEVNULL, stdout=log, stderr=log,
                                   env={**os.environ, 'DOTNET_ROLL_FORWARD': 'Major'})
        try:
            for _ in range(100):
                try:
                    socket.create_connection(('127.0.0.1', PORT), 1).close()
                    break
                except OSError:
                    time.sleep(0.1)
            players = classic()
            if not is_classic:
                recomp(*players)
            assert run.poll() is None, 'the server stopped'
            print('protocol_test: ok')
        except BaseException:
            print(open(folder + '/log').read()[-3000:])
            raise
        finally:
            run.kill()
            run.wait()
