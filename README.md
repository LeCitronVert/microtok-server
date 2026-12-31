# Microtok server

Where players share their microgames, besides the Steam Workshop. Anyone can run one. ASP.NET Core and SQLite, no other service.

| | |
|---|---|
| `core/` | the `.microtok` file format, the word list and the client for servers. Plain .NET, also used by the game |
| `server/` | the server |
| `tests/` | `dotnet test tests/Microtok.Tests.csproj` |
| `deploy/` | the deploy script |

The game includes this repository as a submodule. **A change in `core/` changes the game too**, once it's updated there.

## Try it

```
dotnet run --project server --urls http://localhost:8090
```

## Host it

**Next to a Caddy that runs in Docker**: point a domain at the machine, then

```
git clone <this repository> ~/microtok-server && cd ~/microtok-server
./deploy/deploy.sh microtok.example.com
```

It makes `.env`, starts the server and adds the site to your Caddyfile (checked first, and put back if Caddy refuses it). Run
`./deploy/deploy.sh` again to update: it pulls, rebuilds, backs up to `backups/`, restarts, and goes back to the previous version
if the new one doesn't start.

**With Docker and another proxy**:

```
cp .env.example .env
docker compose up -d --build
```

It listens on `127.0.0.1:8090`: put a reverse proxy with HTTPS in front, the game refuses plain `http` anywhere but on your own computer.
To update: `git pull`, then `docker compose up -d --build`.

**Back up**: everything is in the `data` volume. The deploy script does it before each update. By hand, stop the server
meanwhile, so the database and the packages match:

```
docker compose stop
docker compose run --rm --no-deps --user root --entrypoint tar -v ./backups:/backup microtok czf /backup/microtok.tar.gz -C /data .
docker compose start
```

**Restore**, replacing what's there:

```
docker compose stop
docker compose run --rm --no-deps --user root --entrypoint sh -v ./backups:/backup microtok -c 'rm -rf /data/* && tar xzf /backup/microtok.tar.gz -C /data'
docker compose start
```

## Moderate

`docker compose exec microtok dotnet Microtok.Server.dll <command>`

| | |
|---|---|
| `pending` | what waits for approval, when it's on, oldest first: id, version, name |
| `approve <id> <version>` | make it public. Refused if its author sent another version since you looked |
| `reject <id>` | refuse it. If it's an update, the public version stays |
| `reports` | what players reported, most reported first |
| `hide <id>` | hide a microgame |
| `show <id>` | nothing wrong: show it, forget its reports, and new ones can't hide it until its author changes it |
| `ban <id>` | whoever published it, and hide everything they published |

Titles, authors and descriptions go through a word list (`core/blocklist.txt`: slurs, swearing and the like) and can't contain web
addresses. Add your own words, one per line, to `blocklist.local.txt` in the data folder, then restart the server.

Nothing checks the pictures, the sounds or the text inside a microgame: read the reports. To see everything before it's public, updates
included, set `MICROTOK_APPROVAL=on`. To play one before approving it, take its file and import it in the game:

```
docker compose cp microtok:/data/packages/<id>.pending.microtok .
```

A microgame reported from 3 different addresses hides by itself, until you `show` it. People in the same home count as one. Addresses
themselves aren't kept.

A ban is easy to dodge, since players have no account.

## API

`/api/v1/...`. Errors are `{"error": "<message for the player>"}`. Those marked * need `Authorization: Bearer <64 hex digits>`: whoever
first publishes a microgame with a token is the only one who can update or delete it.

| | |
|---|---|
| `GET info` | `{name, motd, api, publishing}` |
| `GET microgames?search=&page=` | `{items: [{id, title, author, description, updated}], hasMore}`, newest first |
| `GET microgames/{id}/download` | the `.microtok` file |
| `POST microgames` * | the `.microtok` file as the body. New, or an update. 202 when it waits for approval, 204 when it's public |
| `DELETE microgames/{id}` * | |
| `POST microgames/{id}/reports` * | `{reason}` |

Limits, per address: 120 requests a minute, 20 uploads or reports an hour. A microgame is 8 MB at most.

## Licence

MIT.
