# Changelog

## [0.8.0](https://github.com/toeck98/QoffeeAutomat/compare/v0.7.0...v0.8.0) (2026-12-29)


### Features

* **agent:** add G-Helper profile management and switching (T728) ([#216](https://github.com/toeck98/QoffeeAutomat/issues/216)) ([a45dbe2](https://github.com/toeck98/QoffeeAutomat/commit/a45dbe2f85d0c1d5e771bc418addd73d717208a9))
* **agent:** allow first-run password setup from local session (T728) ([#213](https://github.com/toeck98/QoffeeAutomat/issues/213)) ([3350464](https://github.com/toeck98/QoffeeAutomat/commit/3350464eb8436ac9dd677946cb2028d71944c6b9))


### Bug Fixes

* **integration:** wait for entity registration and subscription in fleet tests ([#217](https://github.com/toeck98/QoffeeAutomat/issues/217)) ([02c09e0](https://github.com/toeck98/QoffeeAutomat/commit/02c09e0331e34f4df511b36d4c929e96a56e560e))

## [0.7.0](https://github.com/toeck98/QoffeeAutomat/compare/v0.6.4...v0.7.0) (2026-12-28)


### Features

* **core:** provide power and session actions as system commands ([#210](https://github.com/toeck98/QoffeeAutomat/issues/210)) ([c409f83](https://github.com/toeck98/QoffeeAutomat/commit/c409f8398cd5580056eab0190eabba7b020057bf))

## [0.6.4](https://github.com/toeck98/QoffeeAutomat/compare/v0.6.3...v0.6.4) (2026-12-23)


### Bug Fixes

* **ui:** accurately reflect monitor rotation, geometry and overflow in display preview ([#197](https://github.com/toeck98/QoffeeAutomat/issues/197)) ([a68e177](https://github.com/toeck98/QoffeeAutomat/commit/a68e1772fa5c00cc2361437a395ab7a174778cc9))
* **ui:** fix apps start/stop switch state, label and live refresh ([#196](https://github.com/toeck98/QoffeeAutomat/issues/196)) ([0d4b1d3](https://github.com/toeck98/QoffeeAutomat/commit/0d4b1d3baed9da7e1ffe98d6e991bf7f3d19964f))
* **windows:** fix display profile switching for inactive and rotated monitors ([#194](https://github.com/toeck98/QoffeeAutomat/issues/194)) ([8f5555d](https://github.com/toeck98/QoffeeAutomat/commit/8f5555d34985cb1bd62ebfe5394f5e424117ba8f))
* **windows:** improve audio diagnostics, rename mute switch and fix media controls ([#198](https://github.com/toeck98/QoffeeAutomat/issues/198)) ([7261e18](https://github.com/toeck98/QoffeeAutomat/commit/7261e18c2185b501ca2388d5f4af28ce5cc056ce))


### Performance

* **ci:** optimize test suites, test hosts and CI workflows ([#204](https://github.com/toeck98/QoffeeAutomat/issues/204)) ([252c711](https://github.com/toeck98/QoffeeAutomat/commit/252c711312eabb673377a7034b38d7c025ae9380))

## [0.6.3](https://github.com/toeck98/QoffeeAutomat/compare/v0.6.2...v0.6.3) (2026-12-22)


### Bug Fixes

* **windows:** fix service stop deadlock and self-update installer teardown ([#191](https://github.com/toeck98/QoffeeAutomat/issues/191)) ([205f06b](https://github.com/toeck98/QoffeeAutomat/commit/205f06b48712bc5c4a0ad52653a9902f8361166f))

## [0.6.2](https://github.com/toeck98/QoffeeAutomat/compare/v0.6.1...v0.6.2) (2026-12-22)


### Bug Fixes

* **agent:** scrub logs API, harden loopback Host header, add shell warning and fix SelectBox bindings ([#189](https://github.com/toeck98/QoffeeAutomat/issues/189)) ([5296c8b](https://github.com/toeck98/QoffeeAutomat/commit/5296c8b25b5094129ac14920c038cbdb66147985))

## [0.6.1](https://github.com/toeck98/QoffeeAutomat/compare/v0.6.0...v0.6.1) (2026-12-20)


### Bug Fixes

* **agent:** fix offline WoL start, RDP session tracking, app status and UI polish ([#182](https://github.com/toeck98/QoffeeAutomat/issues/182)) ([7df60e2](https://github.com/toeck98/QoffeeAutomat/commit/7df60e2159ef20c9a627f152eecfa9d3f40c6f3a))

## [0.6.0](https://github.com/toeck98/QoffeeAutomat/compare/v0.5.0...v0.6.0) (2026-12-20)


### Features

* **agent:** add dashboard self-update UX, configurable auto-update and tray update menu/badge (T726) ([#179](https://github.com/toeck98/QoffeeAutomat/issues/179)) ([0a6d16d](https://github.com/toeck98/QoffeeAutomat/commit/0a6d16dfb3d2fc3c0d977fa78bedafe114e353e2))
* **core:** add native display profiles, Windows CCD switching and WebUI editor (T727) ([#180](https://github.com/toeck98/QoffeeAutomat/issues/180)) ([6deaa6d](https://github.com/toeck98/QoffeeAutomat/commit/6deaa6d914647c85d5fc3d23a2602bde6a3d74d4))
* **core:** harden app process matching and add running-process picker (T723) ([#176](https://github.com/toeck98/QoffeeAutomat/issues/176)) ([4ba6c83](https://github.com/toeck98/QoffeeAutomat/commit/4ba6c831484ec9cdb042b947c0b776795228c161))
* **integration:** scale managed apps with central launcher, services, running sensor and opt-in sub-device (T725) ([#178](https://github.com/toeck98/QoffeeAutomat/issues/178)) ([b406cee](https://github.com/toeck98/QoffeeAutomat/commit/b406ceef110dcc8f6fc833a8e22c0493fdf7c497))
* **ui:** add searchable offline MDI icon picker with smart app suggestions (T724) ([#177](https://github.com/toeck98/QoffeeAutomat/issues/177)) ([d200fff](https://github.com/toeck98/QoffeeAutomat/commit/d200fff0fa2bb32ec694ab17094e541b2ddc78ab))


### Bug Fixes

* **ui:** fix MudBlazor 9 dark mode and add theme switcher (T722) ([#175](https://github.com/toeck98/QoffeeAutomat/issues/175)) ([1be385e](https://github.com/toeck98/QoffeeAutomat/commit/1be385e5fa68d0fa41340666926d964a47bb18ad))


### Documentation

* **docs:** plan follow-up improvements (T722-T726) ([#168](https://github.com/toeck98/QoffeeAutomat/issues/168)) ([f6d8a6b](https://github.com/toeck98/QoffeeAutomat/commit/f6d8a6b4e4df9b5671831d6694151882adbc35b6))

## [0.5.0](https://github.com/toeck98/QoffeeAutomat/compare/v0.4.0...v0.5.0) (2026-12-19)


### Features

* **agent:** expose audio and keep-awake controls without duplicate sensors (T719) ([#161](https://github.com/toeck98/QoffeeAutomat/issues/161)) ([60e5ad9](https://github.com/toeck98/QoffeeAutomat/commit/60e5ad9c51b3840c2bccd2256845f20869afae4f))
* **core:** add managed apps with start/stop switch in Home Assistant (T721) ([#160](https://github.com/toeck98/QoffeeAutomat/issues/160)) ([1813a2f](https://github.com/toeck98/QoffeeAutomat/commit/1813a2f2094ba7fc178ffc69793c6e9794a22932))
* **core:** enforce PC-side opt-in for privacy metrics (T718) ([#159](https://github.com/toeck98/QoffeeAutomat/issues/159)) ([ea7d443](https://github.com/toeck98/QoffeeAutomat/commit/ea7d44305d366b36ee2dabf69791120e6e114387))
* **integration:** add central command launcher select entity (T720) ([#158](https://github.com/toeck98/QoffeeAutomat/issues/158)) ([5fc0e3b](https://github.com/toeck98/QoffeeAutomat/commit/5fc0e3b2538a70b8ae771e91a4814cc836929a80))


### Bug Fixes

* **core:** avoid transient zero-byte reads in ConfigWatcherTests ([#156](https://github.com/toeck98/QoffeeAutomat/issues/156)) ([fc386b1](https://github.com/toeck98/QoffeeAutomat/commit/fc386b19e0f5a389a6f1d9502ac96de7751c3155))

## [0.4.0](https://github.com/toeck98/QoffeeAutomat/compare/v0.3.0...v0.4.0) (2026-12-19)


### Features

* **agent:** add update check-on-start toggle and manual check button ([#154](https://github.com/toeck98/QoffeeAutomat/issues/154)) ([f69a501](https://github.com/toeck98/QoffeeAutomat/commit/f69a501c2fe3f970dd4db8bbe91e098bcad2bd9d))


### Bug Fixes

* **windows:** improve service startup, ACL repair and installer setup token UX ([#153](https://github.com/toeck98/QoffeeAutomat/issues/153)) ([5610551](https://github.com/toeck98/QoffeeAutomat/commit/5610551fd6ff05f502af22234004188f3b6c59bf))

## [0.3.0](https://github.com/toeck98/QoffeeAutomat/compare/v0.2.3...v0.3.0) (2026-12-18)


### Features

* **ui:** explain setup token purpose and show Windows and Linux file paths ([#147](https://github.com/toeck98/QoffeeAutomat/issues/147)) ([9d0b98a](https://github.com/toeck98/QoffeeAutomat/commit/9d0b98a966c2c96a06f2bf9f9de5a3558c47a36f))


### Bug Fixes

* **ui:** add missing metric group translations ([#149](https://github.com/toeck98/QoffeeAutomat/issues/149)) ([ea132cc](https://github.com/toeck98/QoffeeAutomat/commit/ea132ccc781043845b2f4ba41e70b6f585d2f670))

## [0.2.3](https://github.com/toeck98/QoffeeAutomat/compare/v0.2.2...v0.2.3) (2026-12-18)


### Bug Fixes

* **ci:** avoid SIGPIPE in release tarball verification under pipefail ([#144](https://github.com/toeck98/QoffeeAutomat/issues/144)) ([68f8077](https://github.com/toeck98/QoffeeAutomat/commit/68f807739f0dccbd6d76e43aa6ff44c2bb30792c))
* **integration:** cancel aiohttp heartbeat timer re-armed during websocket close ([#146](https://github.com/toeck98/QoffeeAutomat/issues/146)) ([f0f2912](https://github.com/toeck98/QoffeeAutomat/commit/f0f29127bb3214bc473d37cda69a244f3d5d232e))

## [0.2.2](https://github.com/toeck98/QoffeeAutomat/compare/v0.2.1...v0.2.2) (2026-12-10)


### Bug Fixes

* **ci:** eliminate timing race conditions across async test suites ([#137](https://github.com/toeck98/QoffeeAutomat/issues/137)) ([501330c](https://github.com/toeck98/QoffeeAutomat/commit/501330c44ebdb6e0d7cd4702b15a63bf4520359d))
* **ci:** parse unquoted ha-app version in release workflow and wait for gateway observer ([#135](https://github.com/toeck98/QoffeeAutomat/issues/135)) ([6a77a1c](https://github.com/toeck98/QoffeeAutomat/commit/6a77a1ce3492cfd3a519928dc423e3db93dce4ac))

## [0.2.1](https://github.com/toeck98/QoffeeAutomat/compare/v0.2.0...v0.2.1) (2026-12-10)


### Bug Fixes

* **agent:** guard StopAsync cancel against concurrent dispose and wait for ha-parameter render ([#134](https://github.com/toeck98/QoffeeAutomat/issues/134)) ([d60bfe7](https://github.com/toeck98/QoffeeAutomat/commit/d60bfe7c020868a4a48dfbcfb3cd01e8cdb72457))
* **ci:** fix e2e socket blocking, config flow menu step, and hotkey test race ([#132](https://github.com/toeck98/QoffeeAutomat/issues/132)) ([4424d9f](https://github.com/toeck98/QoffeeAutomat/commit/4424d9f117251600e973b21f46c1fcb2e235f962))

## [0.2.0](https://github.com/toeck98/QoffeeAutomat/compare/v0.1.0...v0.2.0) (2026-12-08)


### Features

* **agent:** implement M2 agent core (T218) ([#112](https://github.com/toeck98/QoffeeAutomat/issues/112)) ([62e2f56](https://github.com/toeck98/QoffeeAutomat/commit/62e2f56e26a950b37dbcff262b5011eaebb8c1f8))
* **agent:** implement M7 quality-of-life features (T701-T717) ([#117](https://github.com/toeck98/QoffeeAutomat/issues/117)) ([4080825](https://github.com/toeck98/QoffeeAutomat/commit/4080825101f7a671d9e2dde53929ba62c07aa629))
* **hub:** implement M9 central hub, UI, HA route, packaging, and E2E suite (T901-T919) ([#119](https://github.com/toeck98/QoffeeAutomat/issues/119)) ([e40f5f5](https://github.com/toeck98/QoffeeAutomat/commit/e40f5f5da8529c91f517407ff88f6ba3bce6777a))
* **integration:** implement M5 Home Assistant integration (T508) ([#115](https://github.com/toeck98/QoffeeAutomat/issues/115)) ([d2515ff](https://github.com/toeck98/QoffeeAutomat/commit/d2515ff08ea967be51eda09c5538e16a7ae54913))
* **linux:** implement M8 Linux support, systemd integration, bash actions, and packaging (T801-T804) ([#118](https://github.com/toeck98/QoffeeAutomat/issues/118)) ([ad3291c](https://github.com/toeck98/QoffeeAutomat/commit/ad3291ce1ede4fa848063946642b93226613a1c3))
* **protocol:** complete protocol and contracts milestone M1 (T101-T104) ([539af14](https://github.com/toeck98/QoffeeAutomat/commit/539af14588f3a0777a119e5052645dae0b2507ca))
* **protocol:** complete protocol and contracts milestone M1 (T101-T104) ([68412ac](https://github.com/toeck98/QoffeeAutomat/commit/68412ac24887c6c414533b281a3609126846d667))
* **repo:** complete foundation milestone M0 (T002-T011) ([f487a2a](https://github.com/toeck98/QoffeeAutomat/commit/f487a2a432914424a349cf219e87aad142724e1a))
* **repo:** complete foundation milestone M0 (T002-T011) ([97e5076](https://github.com/toeck98/QoffeeAutomat/commit/97e50768c33d9dc7d17c61846b8d8b94a1979838))
* **repo:** implement M6 packaging, release, docs and security review (T607) ([#116](https://github.com/toeck98/QoffeeAutomat/issues/116)) ([9d2124a](https://github.com/toeck98/QoffeeAutomat/commit/9d2124af9a48178faccd0ddd8d4f7a52eebe0328))
* **ui:** implement M4 web UI and smoke tests (T408) ([#114](https://github.com/toeck98/QoffeeAutomat/issues/114)) ([44528ce](https://github.com/toeck98/QoffeeAutomat/commit/44528ce236b015bde2f3028853432605f6eec143))
* **windows:** implement M3 Windows platform and SessionHost (T311) ([#113](https://github.com/toeck98/QoffeeAutomat/issues/113)) ([24495a6](https://github.com/toeck98/QoffeeAutomat/commit/24495a6bd5efc70a74689bd724edc149445fe289))


### Bug Fixes

* **ci:** pin hassfest to 2026.11.0 tag and stabilize flaky tests ([#130](https://github.com/toeck98/QoffeeAutomat/issues/130)) ([1a76b4f](https://github.com/toeck98/QoffeeAutomat/commit/1a76b4fa3e6efbe24031b86239b4d4d40e2be678))
* **ci:** resolve M0 workflow failures in dependabot, hacs, dependency-review and copilot-setup (T007-T011) ([6b4c71d](https://github.com/toeck98/QoffeeAutomat/commit/6b4c71d7b86b2ffe420258b30c263c5983cfacc9))
* **ci:** use space-separated ignore list for hacs/action (T007) ([1a8854b](https://github.com/toeck98/QoffeeAutomat/commit/1a8854b69be5fa466eb573a3017992e41d972a92))
