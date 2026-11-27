self.addEventListener("message", event => {
  event.waitUntil((async () => {
    const cache = await caches.open("yab-fixture");
    await cache.put("/identity", new Response(event.data));
    event.ports[0].postMessage("stored");
  })());
});
