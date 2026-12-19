# SteamVR driver isolation audit

18 December 2026. All 18 retained server logs below recorded two successful server-driver loads, first `unityvrtest` and then `SlimeVR`. The simulated headset identity and private settings alone do not establish exclusive driver loading. These logs do not show that SlimeVR supplied gameplay input or changed any rendered image.

Keep the original readbacks, movement checks, save results and pixel measurements as historical observations. None of these sessions qualifies as a simulator-only pass. This audit covers the five [diagnostic readbacks](simulator-feedback.md#five-simulated-headset-profiles), all ten [gameplay runs](software-status.md#headset-coverage) and the three [example stack replays](compatibility-matrix.md#reproduce-from-retained-evidence). It makes no inference about other sessions or physical devices.

## Reproduce from local evidence

1. Select the five `openvr-*/receipt.json` files with driver SHA-256 `EA01C7A4E3937D1059FB370B855DAB0F5DE37D4405F4B8BF53C540136CE191EB`. The recorded elapsed times sum to 74,176 ms.
2. For each gameplay or stack run, read its `start.log` and match the private `openvr-*` directory to the table. Confirm the game, profile and result in each gameplay `report.json`.
3. Hash the original bytes of `<session>/logs/vrserver.txt` with SHA-256. Confirm the session path in the log and inspect every `Loaded server driver ` line. Each log has exactly two such records. The table contains no raw logs or account paths.

Before new acceptance, verify a private runtime configuration that prevents other drivers from loading, check the complete server-driver inventory before client activity and after shutdown, and preserve the matching receipts. The recorded diagnostic, gameplay and stack passes remain valid for the tested builds. Mixed driver loading alone does not require replacement runs. Retest affected scenarios when changes warrant it. For new gameplay checks, use reviewed disposable saves and verify full restoration.

| Route | Profile or run | Session | Server log SHA-256 |
|---|---|---|---|
| Diagnostic | `quest3` | `openvr-003fa15fad8b44d68f19a8c8bd17de68` | `1931812b0ab3edc45d6df9fe8935eeb7be63a452bff0adf8682be8c9de148325` |
| Diagnostic | `quest2` | `openvr-20c3ce5a30264695b773251132bd54d1` | `c6e0c8a9c647212b13bc2c86082b1abfeb656f51198f48926d1183ec2fdf8716` |
| Diagnostic | `quest3s` | `openvr-2ae4ce690c8a4b338387bec0025b1e8b` | `d6807764890db0e38b385f38ea67a95a47dd435d7c4c9c5a435c04a04b09e6b0` |
| Diagnostic | `index` | `openvr-c193653068fb49acada53b81c65a84e7` | `f1c9fd417600d8fa219cf0ccc20079b1c2ebf92acdc1eede9088f96ce0052265` |
| Diagnostic | `frame` | `openvr-e329fbdd710d47999d2f66faa327dbb4` | `7dbac93c12fce36c1d23d91a5efb69441d4d6237611b62c7c8aad4ffa2c2b38a` |
| Firewatch quest3 | `smoke-8725554afc1544088efb2d4b3b46f714` | `openvr-a3f0cc403dd54094b16af93487e12610` | `5596fa04ad7ab6b17062f78fce9779a82d36391e522b1e21e86f9025a248f1ec` |
| Firewatch quest2 | `smoke-f776e9b60d21423fa59013ae5babeead` | `openvr-843f09c11acd4a209c28e6e210d66863` | `35a4b42e57ac5bcd15e8415d4f93057565633c11d8ca8a70af3b6754e7efb8af` |
| Firewatch quest3s | `smoke-fe94a20b608b42a1992678687667e4f3` | `openvr-ddfd8d3b7b1543fe9b30e6a9da9ebaaa` | `a5446774487fde8405daa5316906fa38d5dd5857686c3fa80212f609c38f0ae6` |
| Firewatch index | `smoke-bdd58940e6d646c8805b8fe811122600` | `openvr-1713251009ce46a2a26cd2aede3954bd` | `84541003e17b6a7d87721354ef7422089170368bc67d00e5fee74d89551ac3a6` |
| Firewatch frame | `smoke-fe907d02806541d884356ee4094daa13` | `openvr-9d5989d3d5934d1c9ba19eabfdcb5e6a` | `e00cc793958c73614f216af001971b3f60844c37ac5d3a90cf5221e464eb8234` |
| OuterWilds index | `smoke-6dd209aa3fde40bab8913a477343fe1d` | `openvr-2da8042aa7904041bc17c8064809c29a` | `317cca3e6b62f48e3e7a76e4264cf9f119f75884b8c903210be42396791923b0` |
| OuterWilds quest2 | `smoke-5b5fef0bfe8c45b4855db5db0d991e10` | `openvr-0586109c83d84990b2d88c2077744f12` | `4904afc678eb93d5c7e909a35ddbbbf9fba7d2b4de60ea9c8cd1851ff46bc12e` |
| OuterWilds quest3s | `smoke-708333f3c60b48ce8d3d3bcf2fd6f76a` | `openvr-5ee426588451464ea308ce4013a2f094` | `00919a67be3016728750acbf15b9fa4adcb4a29dd06a4b57cc404511c932ee23` |
| OuterWilds quest3 | `smoke-973b46cfd4874e7f8e90237d265040dd` | `openvr-37bae64be81948a3a09a93d4283a7705` | `8f256ce751354ea559def1265f7877fbc3d6dfc29c32d554b041bc602d1b7c38` |
| OuterWilds frame | `smoke-d30adf9330df4e21b9a46d09ad7f1a4c` | `openvr-860ee92175a04027a2fdbe0de93aa278` | `edb79b39d3f22bff23bcb9790dbc3a121ef5718beb555dea40ec28487d5ff0d2` |
| Stack | `unity-stack-c6c225d96c7041678fba1743b2ad7c97` | `openvr-e09165909ae54b0c8f7a64e09ea2a26b` | `41c166e88d0df015e192ea42beeccbd6df5331b0928fbb820995b37270a79351` |
| Stack | `unity-stack-30d5c2d05dda40d2ad67a878eb595ba9` | `openvr-b0bbd94e4d1f4ac5ba5a3ddd91596a84` | `a982448b69daab4f36e8c3f32f9712113d716ed0bfe0f83b113688fbdd8a09f9` |
| Stack | `unity-stack-f6dda503113f4890b83be5ce92e6bb4f` | `openvr-b58fdb7ecda148cfbc73de096578a711` | `b163a5d6d7998d092249f4699c627853722a0a3e70ed0ffc5ce20a0548a80708` |

## Diagnostic probe lifecycle

Each of the five diagnostic logs above has **three** no-argument background VRProbe connections. The retained `probe.json` timestamp falls inside the second connection in every case. The [historical reader](https://github.com/JakeGreen2145/UGEVR/blob/5375f8e6f600d99e3da484276a6556a30c1f4e09/scripts/Test-HeadsetProfiles.ps1) could repeat acquisition and overwrite its snapshot. The [shutdown script](https://github.com/JakeGreen2145/UGEVR/blob/5375f8e6f600d99e3da484276a6556a30c1f4e09/scripts/Stop-IsolatedTestHeadset.ps1) opened another probe. The retained snapshot cannot establish why the first invocation did not supply the saved result.

For each of the 15 distinct process IDs, the server recorded a background connection, assigned `system.generated.vrprobe.exe` to that PID, completed the connection, disconnected the same PID, then cleared the application with both the `PID was` and `because ... has exited` records. This establishes the historical application key and event order. It does not prove single-attempt readiness, private driver isolation or current runtime behavior.

To reproduce the timing comparison, verify the five server hashes above and match each `New Connect message` for `VRProbe.exe` with empty arguments to its `ProcessConnected BEGIN` and `SetApplicationPid` entries. Compare the UTC snapshot timestamp converted to Eastern Standard Time (UTC-5 on 18 December) with the local server timestamps for `Processing message VRMsg_Connect` and `ProcessDisconnected processid` for that PID. Gaps below are rounded to the nearest millisecond. The historical snapshots lack independent process lifetime receipts.

| Profile | Sampled PID | Connect to sample (ms) | Sample to disconnect (ms) | Retained probe.json SHA-256 |
|---|---:|---:|---:|---|
| quest3 | 13816 | 53 | 62 | `dd38c321ce9d14f9546ed1046de5b1a8ded5bb960c9dddd2c5ae099c9c701f9e` |
| quest2 | 41460 | 63 | 75 | `d90d5304b27098a050739bb90208b2db4691178a5be56757ef1789ddfe167f9b` |
| quest3s | 12104 | 56 | 61 | `244fd8a368771231cf39801e094ff7d9d12b512f8b0036e05677cabec73093fd` |
| index | 3784 | 57 | 63 | `cffa60120f6448d9453f864dd5c94bdad2f2af5674948931693bc1df7add2c42` |
| frame | 50156 | 60 | 72 | `af444ecf01a0b517b690e6b671f7691a20b3c84d40420713d1fdcfeb7c24a7d4` |
