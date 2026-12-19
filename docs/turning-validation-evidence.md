# Headless authored turning validation

The single queued attempt at `8d73a5670c8db549c26fbcf5be5de5ce4961fd90` passed. Both stages used Unity 2019.4.31f1 with Null graphics and exited zero without timing out. The reviewed replay accepted all 20 phases, including clear and blocked pivots, preservation of composed head position, roomscale rebase and anchor reconciliation, and local versus remote ownership. The process receipts record the deadline outcomes but do not include exact elapsed durations.

Postflight confirmed the exact clean checkout and zero remaining owned processes. The disposable project and logs were retained and the completed queue result released the lease. This evidence covers the synthetic Unity fixture.

The evidence directory is `C:\Users\jakeg\AppData\Local\Temp\ugevr-turning-f34bf403148a4c8fb07eb3c7374ff37e`.

| Artifact | SHA-256 |
| --- | --- |
| build-process.json | `1a18e05dadf29715adc1884e134bc2021f44f07bef5fc944b743ebb27da35a21` |
| player-process.json | `4476a44c0bffbbc86c33463671ac68661944cbd8b111abb928c83907e5f07948` |
| phases.jsonl | `5660adea64b08465b8a7d2b3c1cf9c17bcd192ba1f29ceb07464e44c6f92f096` |
| replay.txt | `dfb635101362899c5feef0fc973dfc8b570a10beb544f9c516f5dedd98113379` |
| cleanup.json | `23c4f3f38fd9fa506bfd0e0b04fd0d47ed888fa49b349d894bbbc434372a9d2f` |
| queue-receipt.json | `7322021af8faf7000e79a362e0cab7880ca5322b90b80b6a04802c2aa6632542` |
