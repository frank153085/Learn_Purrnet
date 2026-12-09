# [1.6.0](https://github.com/PurrNet/PurrDiction/compare/v1.5.0...v1.6.0) (2026-12-02)


### Bug Fixes

* call ModifyExtrapolatedInput on server instead of just copying ([e48f0f1](https://github.com/PurrNet/PurrDiction/commit/e48f0f115a577aa1b3ffb4053b04250ea7a9478d))
* extrapolate skipped and missing inputs, widen relay view cushion ([2b11686](https://github.com/PurrNet/PurrDiction/commit/2b116866f31dae8149d05be439c8eaa876ecd67c))
* Host view relay improvements ([dcd14a7](https://github.com/PurrNet/PurrDiction/commit/dcd14a7152c772c353225d5497564f6bbce89bdc))
* keep relay views within the rewind range ([34e8993](https://github.com/PurrNet/PurrDiction/commit/34e8993250c6ce5096db827d97005ad5ddd63614))
* relayed views keep every sample the relay offset can reach (re-land [#95](https://github.com/PurrNet/PurrDiction/issues/95)) ([bb76cd3](https://github.com/PurrNet/PurrDiction/commit/bb76cd3f1c72c0f5dfdc8ab3f61e4ff08aced801))
* respect tick distance when extrapolating input on the server ([f06465f](https://github.com/PurrNet/PurrDiction/commit/f06465fbbd29aeb9fff9805b21b20ac0ad662c34))


### Features

* relayed views follow an adaptive relay clock ([63e3f87](https://github.com/PurrNet/PurrDiction/commit/63e3f8745b7619c08438b5e66ef049f44d7eb103))
