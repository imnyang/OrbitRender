import { createRoot } from "react-dom/client";
import { App } from "./app";
import "./app/globals.css";

const root = document.getElementById("app");
if (!root) throw new Error("OrbitRender overlay root is missing.");
createRoot(root).render(<App />);
