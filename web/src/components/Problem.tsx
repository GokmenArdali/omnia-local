import type { Problem } from '../api'

/** API hatasını, varsa teknik detayıyla birlikte gösterir. */
export function ProblemNotice({ problem }: { problem: Problem }) {
  if (!problem) return null
  return (
    <div className="notice notice-error" role="alert">
      {problem.message}
      {problem.detail && <details><summary>Detay</summary><pre>{problem.detail}</pre></details>}
    </div>
  )
}
