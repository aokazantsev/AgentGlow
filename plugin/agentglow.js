// AgentGlow plugin version=5 port={{PORT}}
// Пересылает состояние сессий OpenCode программе AgentGlow на 127.0.0.1. Тексты запросов и ответов не пересылаются.
// Плагин ничего не читает у OpenCode кроме событий, не обращается к его серверу и не блокирует его: AGENTGLOW_DISABLE=1 отключает.
import { Plugin } from "@opencode/plugin"

const VERSION = 5
const EVENT_URL = "http://127.0.0.1:{{PORT}}/opencode"
const SEND_TIMEOUT_MS = 1500
const BACKOFF_MS = 10000
const TYPES = [
  "session.created",
  "session.deleted",
  "session.status",
  "session.idle",
  "session.execution.started",
  "session.execution.succeeded",
  "session.execution.failed",
  "session.execution.interrupted",
  "permission.asked",
  "permission.replied",
  "form.created",
  "form.replied",
  "form.cancelled",
]

export default Plugin.define({
  id: "agentglow",
  setup(ctx) {
    if (process.env.AGENTGLOW_DISABLE) return
    const parents = new Map()
    const directories = new Map()
    let backoffUntil = 0

    const send = async (payload) => {
      if (Date.now() < backoffUntil) return
      const controller = new AbortController()
      const timer = setTimeout(() => controller.abort(), SEND_TIMEOUT_MS)
      try {
        await fetch(EVENT_URL, {
          method: "POST",
          headers: { "Content-Type": "application/json", "X-AgentGlow": "1" },
          body: JSON.stringify({ pluginVersion: VERSION, pid: process.pid, parentId: parents.get(payload.sessionId) ?? null, ...payload }),
          signal: controller.signal,
        })
      } catch {
        backoffUntil = Date.now() + BACKOFF_MS
      } finally {
        clearTimeout(timer)
      }
    }

    const directory = (sessionID) => directories.get(sessionID) ?? ctx.location.directory

    const handle = async (event) => {
      const data = event.data ?? {}
      const type = event.type
      const sessionID = data.sessionID ?? data.form?.sessionID

      if (type === "session.created") {
        if (data.parentID) parents.set(data.sessionID, data.parentID)
        if (data.location?.directory) directories.set(data.sessionID, data.location.directory)
        return send({
          kind: "session.created",
          sessionId: data.sessionID,
          parentId: data.parentID ?? null,
          directory: data.location?.directory ?? ctx.location.directory,
        })
      }
      if (type === "session.deleted") {
        directories.delete(data.sessionID)
        parents.delete(data.sessionID)
        return send({ kind: "session.deleted", sessionId: data.sessionID })
      }
      if (!sessionID) return

      if (type === "session.status") {
        const status = data.status?.type
        if (status === "busy") return send({ kind: "busy", sessionId: sessionID, directory: directory(sessionID) })
        if (status === "idle") return send({ kind: "idle", sessionId: sessionID, directory: directory(sessionID) })
        if (status === "retry") return send({ kind: "retry", sessionId: sessionID, directory: directory(sessionID), retryAt: data.status?.next })
        return
      }
      if (type === "session.idle") return send({ kind: "idle", sessionId: sessionID, directory: directory(sessionID) })
      if (type === "session.execution.started") return send({ kind: "busy", sessionId: sessionID, directory: directory(sessionID) })
      if (type === "session.execution.succeeded") return send({ kind: "idle", sessionId: sessionID, directory: directory(sessionID) })
      if (type === "session.execution.failed") {
        return send({ kind: "error", sessionId: sessionID, directory: directory(sessionID), errorName: data.error?.type })
      }
      if (type === "session.execution.interrupted") {
        return send({ kind: "interrupted", sessionId: sessionID, directory: directory(sessionID) })
      }
      if (type === "permission.asked") return send({ kind: "permission.asked", sessionId: sessionID, requestId: data.id, directory: directory(sessionID) })
      if (type === "permission.replied") return send({ kind: "permission.replied", sessionId: sessionID, requestId: data.requestID })
      if (type === "form.created") {
        if (data.form?.metadata?.kind !== "question") return
        return send({ kind: "question.asked", sessionId: sessionID, requestId: data.form?.id, directory: directory(sessionID) })
      }
      if (type === "form.replied") return send({ kind: "question.replied", sessionId: sessionID, requestId: data.id })
      if (type === "form.cancelled") return send({ kind: "question.rejected", sessionId: sessionID, requestId: data.id })
      return
    }

    void send({ kind: "hello", directory: ctx.location.directory })

    const controller = new AbortController()
    void (async () => {
      try {
        for await (const event of ctx.event.subscribe({ types: TYPES, signal: controller.signal })) {
          try {
            await handle(event)
          } catch {}
        }
      } catch {}
    })()

    return () => controller.abort()
  },
})
