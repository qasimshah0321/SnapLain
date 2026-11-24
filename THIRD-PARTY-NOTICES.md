# Third-party notices

SnapLain's own code is under the MIT license (see `LICENSE`). It includes the following third-party work.

## System.Speech

- Package: `System.Speech` 8.0.0 from NuGet (`System.Speech.dll`, installed next to `SnapLain.exe`)
- Used for: captions in the video editor, through the speech recognition built into Windows
- Source: Microsoft, https://github.com/dotnet/runtime
- License: MIT, Copyright (c) .NET Foundation and Contributors

## MediaPipe Selfie Segmentation model

- File: `src/SnapLain/Assets/Models/selfie_segmentation.onnx` (built into `SnapLain.dll`)
- Used for: finding the person in the camera picture, to blur or replace the background in screen recordings
- Source: Google MediaPipe Selfie Segmentation, in the ONNX conversion published at
  https://huggingface.co/onnx-community/mediapipe_selfie_segmentation (`onnx/model.onnx`)
- License: Apache License 2.0, https://www.apache.org/licenses/LICENSE-2.0
- Modification: the file's ONNX IR version field was changed from 10 to 9 so that the Windows ML runtime
  built into Windows can load it. The model's graph and weights are unchanged.

Copyright Google LLC. Licensed under the Apache License, Version 2.0 (the "License"); you may not use this
file except in compliance with the License. Unless required by applicable law or agreed to in writing,
software distributed under the License is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS
OF ANY KIND, either express or implied. See the License for the specific language governing permissions and
limitations under the License.
