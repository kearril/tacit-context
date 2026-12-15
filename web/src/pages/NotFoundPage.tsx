import { Compass } from "lucide-react";
import { Link } from "react-router";
import { useDocumentTitle } from "@/app/use-document-title";
import { Button } from "@/components/ui/button";
import { Empty, EmptyDescription, EmptyHeader, EmptyMedia, EmptyTitle } from "@/components/ui/empty";
import { copy } from "@/copy";
import { paths } from "@/lib/routes";

export function NotFoundPage() {
  useDocumentTitle(copy.notFound.title);
  return (
    <div className="flex min-h-0 flex-1 items-center justify-center p-6">
      <div className="jade-glass w-full max-w-md rounded-[26px] p-8">
        <Empty className="border-0 p-0">
          <EmptyHeader>
            <EmptyMedia variant="icon" className="rounded-2xl">
              <Compass />
            </EmptyMedia>
            <EmptyTitle>{copy.notFound.title}</EmptyTitle>
            <EmptyDescription>{copy.notFound.body}</EmptyDescription>
          </EmptyHeader>
          <Button
            render={<Link to={paths.overview} />}
            nativeButton={false}
            variant="default"
            size="sm"
            className="pressable rounded-full px-5"
          >
            {copy.notFound.back}
          </Button>
        </Empty>
      </div>
    </div>
  );
}
