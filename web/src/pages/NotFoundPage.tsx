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
    <div className="flex flex-1 items-center justify-center p-8">
      <Empty>
        <EmptyHeader>
          <EmptyMedia variant="icon">
            <Compass />
          </EmptyMedia>
          <EmptyTitle>{copy.notFound.title}</EmptyTitle>
          <EmptyDescription>{copy.notFound.body}</EmptyDescription>
        </EmptyHeader>
        <Button render={<Link to={paths.overview} />} nativeButton={false} variant="outline" size="sm">
          {copy.notFound.back}
        </Button>
      </Empty>
    </div>
  );
}
