# Rigged hand model

`right.glb` / `left.glb`: the **generic-hand** model of the W3C Immersive Web Community Group's
[webxr-input-profiles](https://github.com/immersive-web/webxr-input-profiles) (npm `@webxr-input-profiles/assets` 1.0.20,
`dist/profiles/generic-hand/`). MIT licence, Copyright (c) 2019 Amazon (see `LICENSE.md`). Unmodified.

* Rigged and skinned glTF 2.0, 1,360 vertices, 2,314 triangles, 4 joint weights per vertex.
* 25-joint WebXR / OpenXR hand skeleton (`wrist`, `thumb-metacarpal` … `pinky-finger-tip`), joints directly under the armature.

OdySee retargets the 21 tracked hand landmarks onto this skeleton (`src/OdySee.Hands/RiggedHand.cs`) and shows it in the
gesture illustrations and the gesture indicator.
