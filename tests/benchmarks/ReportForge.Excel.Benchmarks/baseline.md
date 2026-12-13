# Baseline

Taken on 2026-12-13 with `--job short` (three iterations: a rough guide, not a tight measurement; the error columns say how rough).
Apple M4, macOS 26.4, .NET SDK 10.0.404. Compare runs from the same kind of machine only.

Documents: a template with one repeating row and a border, a typed list as the model, output to memory.

| Rows | Mean | Allocated |
| ---: | ---: | ---: |
| 1,000 | 35 ms | 9 MB |
| 10,000 | 233 ms (error is large) | 70 MB |
| 100,000 | 808 ms | 660 MB |

Streaming export: 10 columns of mixed types, output to a file.

| Rows | Mean | Allocated | Process memory growth |
| ---: | ---: | ---: | ---: |
| 100,000 | 574 ms | 728 MB (garbage, collected as it goes) | not measured here |
| 500,000 | 2.8 s | 3.7 GB (garbage) | about 22 MB over idle in a separate run (working set sampled every 50 ms) |

The design's budgets (section 7.1): 500,000 rows streamed in 8 s or less with at most 80 MB of growth. Both hold on this machine.
Not yet measured: a Linux CI runner, and a full (non-short) job.
