import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import { asterFolderPreview } from "./vite-folder-preview";
import { asterLanguages } from "./vite-languages";

const host = process.env.TAURI_DEV_HOST;

export default defineConfig({
  plugins: [react(), asterFolderPreview(), asterLanguages()],
  clearScreen: false,
  server: {
    port: 1420,
    strictPort: true,
    host: host || false,
    hmr: host ? { protocol: "ws", host, port: 1421 } : undefined,
    watch: { ignored: ["**/src-tauri/**"] },
  },
  build: {
    target: "chrome120",
  },
});
