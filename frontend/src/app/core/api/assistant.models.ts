import { Cart } from './cart.models';
import { ProductSummary } from './catalog.models';

export type ChatProvider = 'gemini' | 'ollama';

/** Respuesta de POST /api/conversations. */
export interface Conversation {
  conversationId: string;
  createdAt: string;
}

/** Schema ChatMessage. */
export interface ChatMessage {
  messageId: string;
  role: 'user' | 'assistant';
  createdAt: string;
  text?: string;
  inputMode?: 'text' | 'voice';
  reply?: AssistantReply;
}

/** Schema AssistantReply. */
export interface AssistantReply {
  runId: string;
  message: string;
  products: ProductSummary[];
  clarificationQuestion?: string | null;
  comparison?: Comparison | null;
  cartChanged?: boolean;
  cart?: Cart;
  nextAction?: 'cart' | 'checkout';
  degraded: boolean;
}

/** Schema Comparison. */
export interface Comparison {
  productIds?: string[];
  rows?: { attribute?: string; values?: (string | null)[] }[];
}

/** Schema AgentRun. */
export interface AgentRun {
  runId?: string;
  conversationId?: string;
  provider?: ChatProvider;
  model?: string;
  status?: 'completed' | 'degraded' | 'failed';
  stopReason?:
    'final_answer' | 'max_steps' | 'repeated_tool_call' | 'timeout' | 'unrecoverable_error' | 'invalid_output';
  inputTokens?: number;
  outputTokens?: number;
  latencyMs?: number;
  steps?: AgentStep[];
}

export interface AgentStep {
  stepNo?: number;
  kind?: 'llm' | 'tool' | 'guardrail' | 'retry' | 'fallback';
  toolName?: string | null;
  args?: Record<string, unknown> | null;
  resultSummary?: string | null;
  latencyMs?: number;
  error?: string | null;
}
