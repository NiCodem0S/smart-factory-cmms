import Sidebar from './Sidebar'
import { useState, ReactNode } from 'react'
import { NavigationContext } from '../../context/NavigationContext'
import { ProjectGuideProvider } from '../../context/ProjectGuideContext'
import ProjectGuideOverlay from '../guide/ProjectGuideOverlay'

interface AppLayoutProps {
	children: ReactNode
}

export default function AppLayout({ children }: AppLayoutProps) {
	const [isSidebarOpen, setIsSidebarOpen] = useState(false)

	return (
		<ProjectGuideProvider>
			<div
				className='flex h-dvh overflow-hidden transition-colors duration-200'
				style={{ background: 'var(--sf-bg)', color: 'var(--sf-text)' }}
			>
				<Sidebar isOpen={isSidebarOpen} setIsOpen={setIsSidebarOpen} />

				<div className='flex flex-col flex-1 w-full overflow-hidden'>
					<NavigationContext.Provider value={{
						isOpen: isSidebarOpen,
						toggle: () => setIsSidebarOpen(open => !open),
					}}>
						<main className='flex-1 overflow-y-auto'>{children}</main>
					</NavigationContext.Provider>
				</div>

				<ProjectGuideOverlay />
			</div>
		</ProjectGuideProvider>
	)
}
