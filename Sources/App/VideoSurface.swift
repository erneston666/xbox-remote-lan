import SwiftUI
import WebRTC

struct VideoSurface: NSViewRepresentable {
    let track: RTCVideoTrack

    func makeNSView(context: Context) -> RTCMTLNSVideoView {
        let view = RTCMTLNSVideoView(frame: .zero)
        context.coordinator.attach(track, to: view)
        return view
    }

    func updateNSView(_ view: RTCMTLNSVideoView, context: Context) {
        context.coordinator.attach(track, to: view)
    }

    func makeCoordinator() -> Coordinator { Coordinator() }

    static func dismantleNSView(_ view: RTCMTLNSVideoView, coordinator: Coordinator) {
        coordinator.detach(from: view)
    }

    final class Coordinator {
        private var track: RTCVideoTrack?

        func attach(_ track: RTCVideoTrack, to view: RTCMTLNSVideoView) {
            guard self.track !== track else { return }
            detach(from: view)
            self.track = track
            track.add(view)
        }

        func detach(from view: RTCMTLNSVideoView) {
            track?.remove(view)
            track = nil
        }
    }
}
