"use strict";

let enabled = false;
let h264Payloads = new Set();
self.onmessage = ({ data }) => {
    enabled = data.enabled;
    h264Payloads = new Set(data.h264);
};

self.onrtctransform = ({ transformer }) => {
    const tee = new TransformStream({
        transform(frame, controller) {
            if (enabled) {
                const metadata = frame.getMetadata();
                const h264 = metadata.mimeType?.toLowerCase() === "video/h264" || h264Payloads.has(metadata.payloadType);
                if (h264 && frame.data.byteLength > 0 && frame.data.byteLength <= 4 * 1024 * 1024) {
                    const data = frame.data.slice(0);
                    self.postMessage({ timestamp: (metadata.rtpTimestamp ?? frame.timestamp) >>> 0,
                        key: frame.type === "key", data }, [data]);
                }
            }
            controller.enqueue(frame);
        }
    });
    transformer.readable.pipeThrough(tee).pipeTo(transformer.writable).catch(() => {});
};
