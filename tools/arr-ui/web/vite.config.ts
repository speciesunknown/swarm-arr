import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// npm run dev serves the page with hot reload, and passes its questions on to a running arr-ui with --dev (port 7755).
export default defineConfig({
  plugins: [react()],
  build: { outDir: "build", emptyOutDir: true },
  server: { proxy: { "/graphql": "http://localhost:7755", "/ui.json": "http://localhost:7755", "/api": "http://localhost:7755" } },
});
