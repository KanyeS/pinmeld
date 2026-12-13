import { nodeTypes as cardNodeTypes } from "./cards";
import { ShapeNode } from "./shapes/ShapeNode";

/** Every kind of node a board draws: its cards, the comments beside docs, and drawings. */
export const nodeTypes = { ...cardNodeTypes, shape: ShapeNode };
