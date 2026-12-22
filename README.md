# Super Mario Odyssey: Online Server for the PC recomp

The server for [Super Odyssey PC Recomp](https://github.com/mitch030504/super-odyssey-pc-recomp)'s online mod
([the recomp's SMOO-Plus](https://github.com/mitch030504/SMOO-Plus/tree/recomp)), forked from
[Smoo-Plus-Server](https://github.com/SMOO-Plus/Smoo-Plus-Server). Switch and emulator players with SMOO-Plus or the
original mod can join too: they get exactly what the original server sends.

What it adds:

- Players with game 1.0.0 and 1.4.1 play together. The recomp only uses what is new in 1.4.1 (14 outfits) on a server
  that says it knows it, as this one does; players with 1.0.0 see such an outfit as the normal one. Moons, regional
  coins, checkpoints and captures are the same in both versions.
- The recomp shows "Server is full or refused you" instead of being crashed by a full server or a ban.
- Broken packets are dropped instead of passed on to the other players.

## Host a server

There are no ready-made downloads or Docker images yet: until then, build it yourself (see Building).

1. Download the file for your system from [Releases](https://github.com/mitch030504/Smoo-Plus-Server/releases) and put
   it in its own folder. Nothing else has to be installed.
2. Run it (Linux: `chmod +x Server && ./Server`). It writes `settings.json` next to it: change that as you like, then
   type `loadsettings` (a new address or port needs a restart).
3. Friends on your own network connect to your PC's local address, port 1027. For friends elsewhere, forward TCP port
   1027 on your router to that PC and allow it in the firewall (Windows: `firewall-setup.ps1`), then give them your
   public address. Or use a VPN like Tailscale, which needs no open port.

In the game: Mods > Online > Server in the app's menu.

## Building

With the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download) and Git:

```shell
git clone -b recomp https://github.com/mitch030504/Smoo-Plus-Server.git
cd Smoo-Plus-Server
dotnet run --project Server/Server.csproj -c Release
```

`python3 tests/protocol_test.py <folder with the build>/Server.dll` plays through a server's whole protocol.

## Running under systemd

If you have systemd, you can use the existing systemd serivce.

```shell
cp smo.serivce /etc/systemd/system/smo.service
# edit ExecStart to your path for the server executable and change WorkingDirectory to the server directory
chmod +x filepath to the server executable
systemctl enable --now smo.service
# for TTY access i would recommand conspy but there is also reptyr, chvt
```

## Run docker image

If you have [docker](https://docs.docker.com/) on your system, you can build an image from this folder.
That way you don't need the .NET SDK or have to handle executables.

```shell
docker  build  -t smoo-plus-server  .
docker  run  --rm  -it  -p 1027:1027  -v "/$PWD/data/://data/"  smoo-plus-server
# on Windows, depending on the shell you're using, $PWD might not work. Use an absolute path instead.
```

Alternatively there's a `docker-compose.yml` for [docker-compose](https://docs.docker.com/compose/) to simplify the command line options:

```shell
# update server
git pull && docker-compose build

# start server
docker-compose up -d

# open the server cli
docker attach `docker-compose ps -q` --sig-proxy=false

# watch server logs
docker-compose logs --tail=20 --follow

# stop server
docker-compose stop
```

## Commands

Run `help` to get what commands are available in the server console.
Run the `loadsettings` command in the console to update the settings without restarting.
Server address and port will require a server restart, but everything else should update when you run `loadsettings`.

### Aviscribe

[Aviscribe](https://github.com/xTektonic/Aviscribe) multiplayer support is enabled by default and uses the same address and port as the SMOO+ game server. Players create and join rooms from Aviscribe; no additional server port is required.

`aviscribe inspect`: shows the active room, owner, run settings, and players
`aviscribe state`: shows the shared moon state for troubleshooting
`aviscribe end`: closes the active room for every player

[//]: # "TODO: Document all commands, possibly rename them too."

## Settings

### Server

Address: the ip address of the server, default: 0.0.0.0 # this shouldn't be changed  
Port: the port of the server, default 1027  
Maxplayers: the max amount of players that can join, default: 8  
Flip: flips the player upside down, defaults: enabled: true, pov: both  
Scenario: sync's scenario's for all players on the server, default: false  
Banlist: banned people are unable to join the server, default: false  
PersistShines/Moons: Allows the server to remember moon progress across crashes/restarts

### Aviscribe

Enabled: enables Aviscribe multiplayer, default: true  
IdleExpirationMinutes: closes rooms with no run activity, default: 30  
MaximumRunHours: optionally limits the total room lifetime, default: null  
OwnerTimeoutSeconds: transfers ownership when the owner disconnects, default: 45  
WaitTimeoutSeconds: controls how long change requests wait for activity, default: 25  
StateFilename: stores active rooms across server restarts, default: ./aviscribe-runs.json  
MaximumEventsPerRun: limits the number of moon events in one run, default: 20000  
RetainedChangeCount: keeps recent changes for reconnecting players, default: 512  
RetainedEventFeedCount: limits recent activity shown to players, default: 200

### Discord

Note: Token and LogChannel needs to a string puts "" around it  
Token: the token of the bot you want to load into, default: null  
Prefix: the bot prefix to be used, default: $  
LogChannel: logs the server console to that channel, default: null
