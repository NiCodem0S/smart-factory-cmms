import { useState, useEffect, useCallback } from "react"
import { FactoryHallDto } from "../types/factory"
import { fetchHalls } from "../services/factoryHallsService"
import { useAuth } from "../context/AuthContext";


export function useFactoryHalls(enabled = true) {
    const { user } = useAuth();
    const [data, setData] = useState<FactoryHallDto[]>([])
    const [isLoading, setIsLoading] = useState<boolean>(enabled)
    const [error, setError] = useState<string | null>(null)

    const reload = useCallback(async (signal?: AbortSignal) => {
        if (!enabled || !user) {
            if (!user) setData([]);
            setIsLoading(false);
            return;
        }

        setIsLoading(true)
        setError(null)

        try {
            const result = await fetchHalls(signal);
            if (!signal?.aborted) setData(result);
        }
        catch (err: any) {
            if (err.name === 'CanceledError' || err.name === 'AbortError' || err.code === 'ERR_CANCELED') {
                return;
            }
            setError(err.message || 'Unrecognized error during fetching data')
        }
        finally {
            if (!signal?.aborted) setIsLoading(false)
        }
    }, [user?.id, user?.role, enabled])

    useEffect(() => {
        const controller = new AbortController();
        void reload(controller.signal);
        return () => {
            controller.abort()
        }
    }, [reload])

    return { data, isLoading, error, reload }
}