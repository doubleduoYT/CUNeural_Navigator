# CUNeural Navigator

**AI-assisted click-to-move navigation for Casualties: Unknown.**

An experimental accessibility project by DoubDu / HGSoft, extending [CUNeural](https://github.com/doubleduoYT/CUNeural) toward autonomous goal-directed movement. Select a destination with a mouse or touch input; the navigator plans a route and controls movement on your behalf.

> Status: early prototype. No real-game integration or trained navigation model is available yet. Unofficial; not affiliated with the original game developers.

## Planned features

- Click-to-move target selection and cancellation on manual input.
- Hazard-aware routing across platforms, jumps and climbable surfaces.
- Goal-conditioned PPO, with optional transfer learning from compatible CUNeural policies.
- Local, offline inference and eventually ONNX deployment.
- External screen-based integration first; native integration only through authorized interfaces.

## Architecture

Target selection → perception / local map → A* planner → local movement policy → safety controller → input adapter.

The initial Python implementation is a synthetic grid-world prototype, not a working game mod. Movement edges represent candidate actions; a real adapter must validate them against game physics. A* provides a deterministic baseline before adding reinforcement learning. The policy will receive relative goal coordinates, movement state and local observations. Existing CUNeural observation/action compatibility must be checked before transferring weights.

## Development

Python 3.11+; baseline uses only the standard library.

```sh
python -m unittest discover -s tests -v
```

See [ROADMAP.md](ROADMAP.md) for milestones and acceptance criteria.

## Scope and rights

Do not commit game binaries, assets, extracted code, credentials or unauthorized modified builds. Use authorized game copies and permitted interfaces. Initial development targets single-player accessibility, not multiplayer automation. Third-party game rights remain with their respective owners. Licensing of this repository will be determined by its owner.
