# Name Screening Engine

A fast, explainable name-screening service in .NET 8 for sanctions, PEP and adverse-media checks.
It catches the name variations that defeat exact matching (typos, reordered names, accents,
transliterations, dropped middle names) and runs them through a back-pressured
producer/consumer pipeline built for high-volume batch screening.

**Benchmark on a 2-vCPU cloud VM:** 27,700 names/second against a 20,000-entry watchlist
(about 2.4 billion names a day), p95 match latency 0.19 ms, and 93–100% of disguised names caught.

> All watchlist data in this repository is synthetic. The entries in `data/watchlist.sample.csv`
> are invented and labelled `DEMO-*`. No real sanctions list is included.

## Why

Compliance teams have to check customers, counterparties and people named in news articles
against watchlists. Exact string matching misses real hits (`Muhammad Alrashidy` vs
`Mohammed Al-Rashidi`), and naive fuzzy matching against every entry is too slow at volume.
This engine does both jobs: good recall on messy names, at a throughput that holds up
for millions of records a day.

## How it works

```mermaid
flowchart LR
    S[Source<br/>queue / file / API] --> N[Normalize<br/>1 worker]
    N -->|bounded channel| M1[Match worker 1]
    N -->|bounded channel| M2[Match worker 2]
    N -->|bounded channel| Mn[Match worker N]
    M1 --> W[Sink<br/>single writer, batched]
    M2 --> W
    Mn --> W
    W --> DB[(Results store)]
```

1. **Normalize.** Removes accents, punctuation and titles: `Dr. Siobhán O'Callaghan` becomes `siobhan ocallaghan`.
2. **Find candidates.** Every watchlist alias is indexed once by *blocking keys*: the first three
   letters of each word plus its Soundex code. A candidate must share keys on at least two words
   of the query, so a lookup scores a handful of plausible names instead of the whole list.
3. **Score.** Jaro-Winkler similarity on the full name (word order ignored) and word-by-word,
   taking the better of the two. Date of birth and country adjust the score.
4. **Explain.** Every match carries its reasons (`"token match 0.97"`, `"date of birth matches"`),
   so an analyst can see why it was flagged.

### Pipeline design

- **Bounded channels between stages give back-pressure.** If the sink (database) slows down,
  matching pauses instead of filling memory.
- **One sink task writes in batches**, so the results store sees a single writer with no lock
  contention or deadlocks between workers.
- **Fail-fast.** If any stage throws, the others are cancelled and the caller gets the original error.
- **Per-stage latency.** Each worker records its own timings with no locking; the report gives p50, p95 and p99 per stage.

The stage layout mirrors a Kafka consumer group feeding a single-writer storage service. Each
stage can be lifted out into its own deployable service without changing the matching code.

## Benchmark

`dotnet run -c Release --project bench/NameScreening.Bench -- --watchlist 20000 --requests 200000`

Measured on a 2-vCPU Linux cloud VM, .NET 8, 2 match workers. Of the 200,000 names, 2%
are disguised copies of watchlist names; the rest are random synthetic names.

**Throughput:** 200,000 names in 7.2 s, **27,697 names/second**.

| Stage | Items | p50 (µs) | p95 (µs) | p99 (µs) |
|---|---:|---:|---:|---:|
| normalize | 200,000 | 0.6 | 2.1 | 4.1 |
| match | 200,000 | 28.2 | 188.1 | 737.0 |
| sink (per batch of 500) | 400 | 92.6 | 238.6 | 895.0 |

| Disguise applied to a listed name | Planted | Caught | Recall |
|---|---:|---:|---:|
| Accents, capitals and a title added | 821 | 821 | 100.0% |
| Hyphenated | 469 | 469 | 100.0% |
| Middle name dropped | 312 | 312 | 100.0% |
| Word order reversed | 820 | 820 | 100.0% |
| Typo: two letters swapped | 814 | 782 | 96.1% |
| Typo: one letter missing | 804 | 752 | 93.5% |

Random names flagged for review: 1.27%. Screening tools are tuned to over-flag rather than
miss, and the threshold (`Matching:Threshold`, default 0.88) moves this trade-off.

### A trade-off I measured

The first version blocked on **two**-letter prefixes. It caught slightly more single-letter
typos but scored far too many candidates per lookup. Moving to **three**-letter prefixes,
with Soundex still catching spelling variants, gave this on a 20,000-name run:

| Blocking key | Throughput | Match p95 | Recall, missing-letter typos |
|---|---:|---:|---:|
| 2-letter prefix + Soundex | 2,567 names/s | 2,911 µs | 96.2% |
| 3-letter prefix + Soundex | 6,393 names/s | 288 µs | 92.4% |

That is 2.5x the throughput and 10x lower p95 for about 4 points of recall on one typo class.
The 200,000-name run is faster again because the runtime is fully warmed up.

## Run it

Requirements: .NET 8 SDK.

```bash
dotnet test                                   # 34 tests
dotnet run --project src/NameScreening.Api    # http://localhost:5099
```

```bash
curl -X POST http://localhost:5099/api/screenings \
  -H "Content-Type: application/json" \
  -d '{"referenceId":"cust-001","name":"Muhammad Alrashidy","country":"AE"}'
```

```json
{
  "referenceId": "cust-001",
  "inputName": "Muhammad Alrashidy",
  "matches": [
    {
      "entryId": "WL-0002",
      "matchedName": "Muhammad Alrashidi",
      "listSource": "DEMO-SANCTIONS",
      "score": 0.9778,
      "reasons": ["full-name match 0.98", "country matches"]
    }
  ],
  "isPotentialHit": true
}
```

More examples are in `src/NameScreening.Api/requests.http`. Endpoints:

| Method | Path | Purpose |
|---|---|---|
| GET | `/health` | Status and watchlist size |
| POST | `/api/screenings` | Screen one name |
| POST | `/api/screenings/batch` | Screen up to 1,000 names in parallel |

Docker:

```bash
docker build -t name-screening .
docker run -p 8080:8080 name-screening
```

## Project layout

```
src/NameScreening.Core       normalisation, Jaro-Winkler, Soundex, index, matcher (no dependencies)
src/NameScreening.Pipeline   channel-based pipeline with back-pressure and latency stats
src/NameScreening.Api        ASP.NET Core minimal API
bench/NameScreening.Bench    synthetic end-to-end benchmark
tests/NameScreening.Tests    xUnit tests
```

## Roadmap

- Kafka consumer as a pipeline source, with commit-after-sink for at-least-once processing
- PostgreSQL sink using batched `COPY` for results
- Transliteration for non-Latin scripts (Cyrillic, Arabic) before matching
- Watchlist hot-reload when a new list version is published

## Author

Bharat Kumar Choudhary · [Zerolock Systems](https://zerolocksystems.help) · hello@zerolocksystems.help

.NET backend engineering for compliance and data-heavy platforms.

## License

MIT
