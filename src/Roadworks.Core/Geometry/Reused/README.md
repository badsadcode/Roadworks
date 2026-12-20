# Sums of shapes without garbage

`Shapes.Union`, `Without`, `Common` and `Grow` used to be NetTopologySuite's. It makes an object for every point and every
edge, and that was 850 of the 1070 MB one piece of 256 m threw away. The files here do **the same steps in the same order
with the same arithmetic**, on arrays that are kept and used again (`Pile`). So the results are the same to the last bit,
and `ReusedTests` holds them against the library's own.

| | does what the library does in |
|---|---|
| `Robust.cs` | `CGAlgorithmsDD`, `RobustLineIntersector`, `Orientation`, `DistanceComputer` |
| `Noder.cs` | `MCIndexNoder`, `SegmentNodeList`, `FastNodingValidator`, `SnappingNoder`, `HPRtree` |
| `Overlay.cs` | `OverlayNG`, `OverlayNGRobust` |
| `Grower.cs` | `BufferOp` with round corners, for areas |
| `Shelf.cs`, `Workshop.cs` | geometries, `IndexedPointInAreaLocator`, `CascadedPolygonUnion`, `STRtree` |

- Anything odd (two edges exactly on top of each other, depths that contradict each other, a hole without an outer ring)
  ends in "no", and `Shapes` asks the library itself. Do not mend such cases here; that is what the fallback is for.
- Some steps look strange: the same point collected twice, a ring that begins at its second point. They are like that in the
  library, and the order of rings and points depends on them. Change nothing for beauty without running `ReusedTests` and
  `roadworks prints`.
- A workshop is for one thread at a time. `Workshop` lends them out.

Follows NetTopologySuite 2.6.0, Copyright © 2006-2025 NetTopologySuite team, Diego Guidi, John Diss, Felix Obermaier, Todd
Jackson, Joe Amenta (BSD-3-Clause), itself a port of the JTS Topology Suite by Martin Davis. Its licence:

> Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following
> conditions are met: 1. Redistributions of source code must retain the above copyright notice, this list of conditions and
> the following disclaimer. 2. Redistributions in binary form must reproduce the above copyright notice, this list of
> conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.
> 3. Neither the name of the copyright holder nor the names of its contributors may be used to endorse or promote products
> derived from this software without specific prior written permission.
>
> THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES,
> INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
> DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL,
> EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF
> USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT
> LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED
> OF THE POSSIBILITY OF SUCH DAMAGE.
